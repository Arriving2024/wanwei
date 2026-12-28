using Microsoft.Win32;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Wanwei;

internal sealed class PocketWindow : Window
{
    private readonly TextBox ssid=new(){MaxLength=32};
    private readonly PasswordBox password=new(){MaxLength=63};
    private readonly TextBox port=new(){MaxLength=5};
    private readonly PasswordBox pin=new(){MaxLength=8};
    private readonly TextBlock status=HubUi.Label("等待输入手机屏幕上的连接信息",15,HubUi.Accent,true,10);
    private readonly TextBlock detail=HubUi.Label("",14,HubUi.Muted,false,5);
    private readonly Button start=HubUi.Action("核对信息并连接",true);
    private readonly Button discover=HubUi.Action("查找附近万维  ·  7 秒",false,0);
    private readonly TextBlock nearby=HubUi.Label("手机勾选蓝牙发现后，可自动查找名称和端口。",14,HubUi.Blue,false,2);
    private CancellationTokenSource? discovery;
    private readonly Button stop=HubUi.Action("取消并恢复 Wi-Fi");
    private readonly CheckBox replace=new(){Content="我知道电脑可能暂时离开原 Wi-Fi",Foreground=HubUi.Text,Margin=new(0,14,0,4)};
    private CancellationTokenSource? session;
    private bool closeRequested;

    internal PocketWindow()
    {
        HubUi.WindowStyle(this,"万维  ·  附近收发",936,824);
        var page=new StackPanel {Margin=new(30,22,30,30)};
        page.Children.Add(HubUi.Label("让手机和电脑直接连接",26,null,true));
        page.Children.Add(HubUi.Label("先在安卓万维里选择「通过临时 Wi-Fi 发送」或「让对方发给我」。电脑端会在结束时尝试恢复原连接。",15,HubUi.Muted,false,6));
        var options=HubUi.Pair(discover,nearby,1,2.15);
        options.Margin=new(0,14,0,0);
        nearby.VerticalAlignment=VerticalAlignment.Center;
        page.Children.Add(options);
        Border Panel(string caption,string a,Control first,string b,Control second,string note)
        {
            var side=new StackPanel();
            side.Children.Add(HubUi.Label(caption,17,HubUi.Accent,true));
            side.Children.Add(HubUi.Label(a,14,HubUi.Muted,false,12)); HubUi.Field(first,a);side.Children.Add(first);
            side.Children.Add(HubUi.Label(b,14,HubUi.Muted,false,8));HubUi.Field(second,b);side.Children.Add(second);
            var tip=HubUi.Label(note,13,HubUi.Muted,false,9);tip.MinHeight=44;side.Children.Add(tip);
            return HubUi.Box(side,16,18);
        }
        page.Children.Add(HubUi.Pair(
            Panel("01   手机第一个码","临时 Wi-Fi 名称",ssid,"临时 Wi-Fi 密码",password,"填写二维码下方的名称和密码。电脑暂时不用手动切换网络。"),
            Panel("02   手机第二个码","地址最后的端口数字",port,"8 位收发码（不含空格）",pin,"在手机点「显示第二个码」。只填网址中最后一个冒号后的数字，电脑自动识别手机地址。")));
        page.Children.Add(HubUi.Label("适用于单张无线网卡和兼容 WPA2 的临时 Wi-Fi。仅有 Wi-Fi 链路保护，请与可信设备当面使用，避免敏感文件。",14,HubUi.Warning,false,16));
        page.Children.Add(replace);
        page.Children.Add(HubUi.Pair(start,stop,1.5,1));
        page.Children.Add(status);page.Children.Add(detail);
        var help=HubUi.Label("无法自动换网时，可手动加入手机临时 Wi-Fi，再用浏览器打开第二个码下方的完整地址。",13,HubUi.Muted,false,10);
        page.Children.Add(help);
        Content=HubUi.Scroll(page);
        stop.IsEnabled=false;
        start.Click+=async (_,_)=>await RunAsync();
        stop.Click+=(_,_)=>Cancel();
        discover.Click+=async (_,_)=>await DiscoverAsync();
        Closing+=(_,e)=>{
            discovery?.Cancel();
            if(session==null)return;
            e.Cancel=true;closeRequested=true;Cancel();
        };
        Closed+=(_,_)=>{ssid.Clear();password.Clear();pin.Clear();port.Clear();};
    }
    private void Cancel()
    {
        session?.Cancel();
        stop.IsEnabled=false;
        status.Text="正在结束，请等待网络恢复检查…";
    }

    private void Working(bool busy)
    {
        foreach(Control entry in new Control[]{ssid,password,port,pin,replace,start,discover})entry.IsEnabled=!busy;
        stop.IsEnabled=busy;
    }
    private async Task DiscoverAsync()
    {
        if(discovery!=null){discovery.Cancel();return;}
        if(session!=null || !start.IsEnabled)return;
        using var scan=new CancellationTokenSource();
        discovery=scan;
        start.IsEnabled=false;discover.Content="停止查找";
        nearby.Text="正在查找手机广播和对应 Wi-Fi，不会自动换网…";
        try{
            var hits=await Task.Run(()=>PocketDiscovery.FindAsync(scan.Token),scan.Token);
            scan.Token.ThrowIfCancellationRequested();
            if(hits.Count==1){
                var phone=hits[0];
                ssid.Text=phone.Ssid;port.Text=phone.Port.ToString();
                password.Clear();pin.Clear();replace.IsChecked=false;
                nearby.Text="找到万维  "+phone.Tag+"。请核对标记和网络名，再填密码和收发码。";
                password.Focus();
            }else nearby.Text=hits.Count==0?
                "未匹配到临时网络。请检查蓝牙和位置权限，也可手填。":
                "附近有多个万维，请手动填写目标网络和端口。";
        }catch(OperationCanceledException){nearby.Text="已停止查找，未切换网络。";}
        catch(Exception){nearby.Text="系统未能完成发现，请检查权限或直接手动填写。";}
        finally{
            discovery=null;start.IsEnabled=true;discover.Content="查找附近万维  ·  7 秒";
        }
    }
    private static string Size(long bytes)=>LargeTransfer.Size(bytes);
    private async Task RunAsync()
    {
        if(session!=null||discovery!=null)return;
        string name=ssid.Text, secret=password.Password, code=pin.Password;
        detail.Text="";
        if(replace.IsChecked!=true){status.Text="请先确认换网提示。远程控制时请等到能现场操作再继续。";return;}
        try { LocalWifiClientPolicy.ValidateRequest(name,secret,1); }
        catch {status.Text="请核对临时 Wi-Fi 名称和密码，区分大小写。";return;}
        if(!int.TryParse(port.Text,out int number)||number is <1024 or >65535||code.Length!=8||code.Any(c=>!char.IsAsciiDigit(c))){
            status.Text="请检查端口数字和 8 位收发码。";return;
        }
        if(!WirelessSessionGate.TryEnter()){status.Text="无线任务正在使用中，或上次恢复未确认。请先检查原 Wi-Fi。";return;}
        using var cts=new CancellationTokenSource(TimeSpan.FromMinutes(5));
        session=cts;
        Working(true);
        ssid.Clear();password.Clear();pin.Clear();port.Clear();replace.IsChecked=false;
        LocalWifiClient? owner=null;
        LocalWifiRestoreSnapshot? restored=null;
        string outcome="没有传输文件";
        bool attempted=false;
        try {
            status.Text="正在连接手机，可能暂时无法上网…";
            owner=await LocalWifiClient.ConnectAsync(name,secret,1,true,cts.Token);
            var path=await owner.CreateTransferPathAsync(cts.Token);
            using var client=new PocketClient(path,number,code);
            detail.Text=await Task.Run(()=>RadioQuality.Read(path.InterfaceId),cts.Token);
            status.Text="正在核对本次收发信息…";
            var incoming=await client.InspectAsync(cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            if(incoming==null) {
                var picker=new OpenFileDialog {Title="选择一份发给身边手机的文件",Multiselect=false,CheckFileExists=true,DereferenceLinks=false};
                if (picker.ShowDialog(this)!=true) return;
                var file=new FileInfo(picker.FileName);
                if (file.Length>PocketClient.MaxBytes || !PocketClient.ValidName(file.Name)){
                    outcome="请检查文件大小和名称，文件名最长 200 个 UTF-8 字节。";return;}
                if(MessageBox.Show(this,$"发送给本次连接的手机？\n\n{file.Name}\n{Size(file.Length)}","万维 · 确认发送",
                    MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                cts.Token.ThrowIfCancellationRequested();
                attempted=true;status.Text="请在手机上核对并接收，确认后将传送文件…";
                long began=Environment.TickCount64;
                cts.CancelAfter(TimeSpan.FromSeconds(LargeTransfer.IdleSeconds));
                var digest=await client.UploadAsync(file.FullName,cts.Token,new Progress<long>(bytes=>{
                    if(ReferenceEquals(session,cts)&&!cts.IsCancellationRequested){
                        cts.CancelAfter(TimeSpan.FromSeconds(LargeTransfer.IdleSeconds));
                        status.Text="发送中  "+Size(bytes)+" / "+Size(file.Length)+LargeTransfer.Rate(bytes,began);
                    }
                }));
                outcome="手机已收齐，SHA-256 一致。请在手机上另存。"+LargeTransfer.Rate(file.Length,began);
                detail.Text="SHA-256    "+digest;
            } else {
                if(MessageBox.Show(this,$"接收这份文件？\n\n{incoming.Name}\n{Size(incoming.Bytes)}\n\n请只保存来自可信设备的文件。",
                    "万维 · 确认接收",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                var picker=new SaveFileDialog {Title="另存到新文件，不覆盖同名文件",FileName=incoming.Name,AddExtension=false,OverwritePrompt=false};
                if(picker.ShowDialog(this)!=true)return;
                if(File.Exists(picker.FileName)|| Directory.Exists(picker.FileName)){ outcome="目标已存在，未覆盖。请使用新文件名。";return; }
                cts.Token.ThrowIfCancellationRequested();
                attempted=true;status.Text="请在手机上确认发送…";
                long began=Environment.TickCount64;
                cts.CancelAfter(TimeSpan.FromSeconds(LargeTransfer.IdleSeconds));
                var digest=await client.DownloadAsync(picker.FileName,new Progress<long>(bytes=>{
                    if(ReferenceEquals(session,cts)&&!cts.IsCancellationRequested){
                        cts.CancelAfter(bytes==incoming.Bytes ? Timeout.InfiniteTimeSpan : TimeSpan.FromSeconds(LargeTransfer.IdleSeconds));
                        status.Text=bytes==incoming.Bytes?"文件已到达，正在从磁盘重新读取校验…":
                            "接收中  "+Size(bytes)+" / "+Size(incoming.Bytes)+LargeTransfer.Rate(bytes,began);
                    }
                }),cts.Token);
                outcome="文件已保存，重新读取后的 SHA-256 一致。"+LargeTransfer.Rate(incoming.Bytes,began);
                detail.Text="SHA-256    "+digest;
            }
        } catch (OperationCanceledException) { outcome="本次收发已取消或到期，请核对双方结果。"; }
        catch (LocalWifiClientException ex) {
            restored=ex.Restoration;
            outcome=ex.Code switch {
                "LOCAL_WIFI_CONNECT_TIMEOUT"=>"连接超时，请核对手机第一个码和 Wi-Fi 状态。",
                "LOCAL_WIFI_TARGET_EQUALS_BASELINE"=>"已手动连接该网络，可以直接用浏览器打开收发页。",
                "LOCAL_WIFI_CANCELLED"=>"已取消本次连接。",
                _=>"系统未能确认临时连接。可用手动加入加浏览器方式。"
            };
        } catch (HttpRequestException e) when (e.StatusCode!=null) {
            outcome=(int)e.StatusCode switch {403=>"收发码不符、其他设备已配对或手机拒绝了这次请求。",410=>"此码已使用，请重新开始。",429=>"错误次数过多，请重新创建临时连接。",507=>"手机暂存空间不足，请预留文件大小加 64 MiB。",_=>"手机未能处理此次请求。"};
        } catch (GuestFailure failure) { outcome=failure.Message; }
        catch (InvalidDataException) { outcome="文件或回执校验未通过，请核对手机结果。"; }
        catch (Exception) { outcome=attempted?"传输结果未确认，请检查手机和保存位置。":"未连接到收发服务，请核对此次端口和网络。"; }
        finally {
            stop.IsEnabled=false;
            status.Text="正在检查原网络恢复情况…";
            try { if(owner!=null)restored=await owner.RestoreAsync(); }
            catch { outcome+="  恢复状态未知。"; }
            bool confirmed=restored?.Confirmed??(owner==null);
            WirelessSessionGate.Release(confirmed);
            session=null;
            Working(false);
            start.IsEnabled=confirmed;
            status.Foreground=confirmed?HubUi.Accent:HubUi.Warning;
            status.Text=outcome+"  "+(restored?.Status=="different_connection_preserved"?"已保留当前其他网络。请核对 Wi-Fi，再重启万维开始下一轮。":
                restored is {Attempted:true,Confirmed:true}?"原网络状态已恢复。":!confirmed?"原网络恢复未确认，请手动检查。":"请检查当前 Wi-Fi。");
            if(!confirmed&&closeRequested)MessageBox.Show(this,status.Text,"万维 · 网络恢复",MessageBoxButton.OK,MessageBoxImage.Warning);
            if(closeRequested) _ = Dispatcher.BeginInvoke(new Action(Close));
        }
    }
}
