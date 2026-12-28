using Microsoft.Win32;
using QRCoder;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Wanwei;

internal sealed class GuestWindow : Window
{
    private readonly StackPanel page=new(){Margin=new(32,26,32,30)};
    private readonly TextBlock status=HubUi.Label("",15,HubUi.Blue,true,16);
    private readonly TextBlock timer=HubUi.Label("",14,HubUi.Muted,false,8);
    private readonly Button send=HubUi.Action("选择一份文件",true);
    private readonly Button receive=HubUi.Action("接收文件");
    private readonly Button end=HubUi.Action("停止并关闭临时 Wi-Fi");
    private readonly CheckBox aware=new(){
        Foreground=HubUi.Text,Margin=new(0,20,0,0),
        Content="我知道原 Wi-Fi 可能受影响，只和身边可信的设备试传非敏感文件"
    };
    private CancellationTokenSource? session;
    private GuestServer? pending;
    private GuestServer.FileInfoView? unsaved;
    private bool closeAfter,uncertain,saving;
    private readonly DispatcherTimer clock=new(){Interval=TimeSpan.FromSeconds(1)};
    private long until;
    private long started;
    private long goal;

    internal GuestWindow()
    {
        HubUi.WindowStyle(this,"万维  ·  电脑开临时 Wi-Fi",912,765);
        var content=HubUi.Scroll(page);
        content.HorizontalContentAlignment=HorizontalAlignment.Stretch;
        Content=content;
        send.Click+=async (_,_)=>{
            if(!Ready())return;
            var picker=new OpenFileDialog { Title="选择一份文件，支持多 GiB 视频",Multiselect=false,CheckFileExists=true };
            if(picker.ShowDialog(this)==true)await Start(picker.FileName);
        };
        receive.Click+=async (_,_)=>{if(Ready())await Start(null);};
        end.Click+=(_,_)=>{session?.Cancel();end.IsEnabled=false;};
        clock.Tick+=(_,_)=>Countdown();
        Closing+=(_,e)=>{
            if(saving){e.Cancel=true;return;}
            if(session!=null){e.Cancel=true;closeAfter=true;session.Cancel();return;}
            if(unsaved!=null){
                e.Cancel=true;
                if(DiscardConfirmed())_=Discard(true);
            }
        };
        Home("");
    }
    private bool Ready()
    {
        if(session!=null||pending!=null||uncertain)return false;
        if(aware.IsChecked!=true){status.Text="开始前，请先核对下方临时换网提示。";return false;}
        return true;
    }
    private void Heading(string title,string detail)
    {
        page.Children.Clear();
        page.Children.Add(HubUi.Label("万维    /    电脑建网    ·    实验",15,HubUi.Accent,true));
        page.Children.Add(HubUi.Label(title,28,null,true,12));
        page.Children.Add(HubUi.Label(detail,15,HubUi.Muted,false,5));
        ((ScrollViewer)Content).ScrollToTop();
    }
    private void Home(string note)
    {
        Heading("让对方扫码","iPhone、iPad、安卓或另一台电脑都可以尝试。对方只需相机和浏览器。");
        var steps=new StackPanel();
        steps.Children.Add(HubUi.Label("01    由这台电脑创建临时 Wi-Fi",18,null,true));
        steps.Children.Add(HubUi.Label("电脑需要开启无线功能，网卡和驱动需支持 Wi-Fi Direct。无需共用路由器，双方都不用登录。",15,HubUi.Muted,false,6));
        steps.Children.Add(HubUi.Label("02    对方按顺序扫码，在电脑上确认",18,null,true,18));
        steps.Children.Add(HubUi.Label("先加入临时网络，再打开收发页。输入 8 位收发码后核对文件。5 分钟内确认，传输中有进展会自动续时。收到的大文件暂存后请另存，需留出两份空间。",15,HubUi.Muted,false,6));
        page.Children.Add(HubUi.Box(steps,18,19));
        page.Children.Add(HubUi.Label("访客页使用本地 HTTP，只有无线链路保护。此连接不共享上网。遇到防火墙或网卡限制时请结束，保留系统防护。",14,HubUi.Warning,false,17));
        aware.IsChecked=false;
        page.Children.Add(aware);
        // Detach reusable buttons from their previous panel.
        if(send.Parent is Panel a)a.Children.Remove(send);
        if(receive.Parent is Panel b)b.Children.Remove(receive);
        send.IsEnabled=receive.IsEnabled=!uncertain;
        page.Children.Add(HubUi.Pair(send,receive));
        status.Text=note;
        page.Children.Add(status);
    }
    internal static byte[] Qr(string value)
    {
        using var code=QRCodeGenerator.GenerateQrCode(value,QRCodeGenerator.ECCLevel.M);
        using var image=new PngByteQRCode(code);
        return image.GetGraphic(8);
    }
    internal static Border Step(string title,string qr,string first,string second)
    {
        var box=new StackPanel {MinWidth=280};
        box.Children.Add(HubUi.Label(title,17,HubUi.Accent,true));
        var bitmap=new BitmapImage();
        using(var data=new MemoryStream(Qr(qr))){
            bitmap.BeginInit(); bitmap.CacheOption=BitmapCacheOption.OnLoad;
            bitmap.StreamSource=data;bitmap.EndInit();bitmap.Freeze();
        }
        var icon=new Image{Source=bitmap,Width=220,Height=220,Margin=new(0,12,0,8)};
        RenderOptions.SetBitmapScalingMode(icon,BitmapScalingMode.NearestNeighbor);
        box.Children.Add(icon);
        foreach(var s in new[]{first,second}){
            var line=HubUi.Label(s,15,null,true,5);
            line.TextAlignment=TextAlignment.Center;box.Children.Add(line);
        }
        return HubUi.Box(box,16,16);
    }
    internal void ShowCodes(string wifi,string key,string url,string pin,string? file)
    {
        Heading(file==null?"等待对方发给电脑":"等待对方接收",file??"对方选好文件后，请在这台电脑上确认。");
        page.Children.Add(HubUi.Pair(
            Step("01   加入临时 Wi-Fi",$"WIFI:T:WPA;S:{wifi};P:{key};;",wifi,"密码   "+key),
            Step("02   打开收发页",url,url,"收发码   "+pin[..4]+"  "+pin[4..])));
        Countdown();
        page.Children.Add(timer);
        status.Text="无需互联网。对方扫码后，请留意电脑上的确认请求。";
        page.Children.Add(status);page.Children.Add(end);
        page.Children.Add(HubUi.Label("如果收发页打不开，请检查临时网络和系统权限。请勿关闭防火墙或转发二维码。",14,HubUi.Muted,false,8));
    }
    private void Countdown()
    {
        long seconds=Math.Max(0,(until-Environment.TickCount64+999)/1000);
        timer.Text=started!=0?"传输中  ·  连续两分钟无进度会停止":until==0?"界面示例   ·   已使用虚构的网络信息":$"临时网络剩余  {seconds/60:D2} 分 {seconds%60:D2} 秒";
    }
    private async Task<bool> Confirm(GuestServer.Decision decision,CancellationToken token)
    {
        var answer=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await Dispatcher.InvokeAsync(()=>{
            if(token.IsCancellationRequested || session==null || !IsVisible){answer.TrySetResult(false);return;}
            var dialog=new Window{Owner=this,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false};
            HubUi.WindowStyle(dialog,"万维  ·  核对本次文件",540,365);
            dialog.MinHeight=305;dialog.MinWidth=460;dialog.Height=365;
            var box=new StackPanel{Margin=new(26)};
            box.Children.Add(HubUi.Label(decision.Download?"确认发出这份文件？":"允许接收这份文件？",21,null,true));
            box.Children.Add(HubUi.Label(decision.Name+"   ·   "+decision.Bytes.ToString("N0")+" 字节",15,HubUi.Blue,true,14));
            box.Children.Add(HubUi.Label("仅当你刚在身边的设备上操作过时才接受。45 秒内未确认将自动拒绝。",15,HubUi.Muted,false,12));
            var no=HubUi.Action("拒绝");var yes=HubUi.Action(decision.Download?"确认发送":"接收",true);
            box.Children.Add(HubUi.Pair(no,yes));dialog.Content=HubUi.Scroll(box);
            no.Click+=(_,_)=>dialog.Close();
            yes.Click+=(_,_)=>{
                if(!token.IsCancellationRequested && session is { IsCancellationRequested:false } live) {
                    live.CancelAfter(TimeSpan.FromSeconds(LargeTransfer.IdleSeconds));
                    started=Environment.TickCount64; goal=decision.Bytes;
                    answer.TrySetResult(true);
                }
                dialog.Close();
            };
            dialog.Closed+=(_,_)=>answer.TrySetResult(false);
            using var cancel=token.Register(()=>Dispatcher.BeginInvoke(new Action(()=>{if(dialog.IsVisible)dialog.Close();})));
            dialog.ShowDialog();
        });
        return await answer.Task.ConfigureAwait(false);
    }
    private async Task Start(string? file)
    {
        using var cts=new CancellationTokenSource(TimeSpan.FromMinutes(30));
        session=cts;
        end.IsEnabled=true;
        Heading("正在准备临时 Wi-Fi","仅在本次新建的无线网卡上提供收发。");
        status.Text="正在检查电脑的无线功能…";
        page.Children.Add(status);page.Children.Add(end);
        var radio=new GuestRadio();
        GuestServer? server=null;
        string outcome="本次已结束。";
        started=0;goal=0;until=0;
        var progress=new Progress<long>(n=>{
            if(session==cts&&!cts.IsCancellationRequested && started!=0){
                cts.CancelAfter(TimeSpan.FromSeconds(LargeTransfer.IdleSeconds));
                status.Text="已传输  "+LargeTransfer.Size(n)+" / "+LargeTransfer.Size(goal)+LargeTransfer.Rate(n,started);
            }
        });
        try {
            await Task.Run(()=>radio.StartAsync(cts.Token),cts.Token);
            if(file!=null)status.Text="正在读取源文件并计算 SHA-256，大文件需要一些时间…";
            server=await Task.Run(()=>GuestServer.OpenAsync(radio,file,Confirm,progress,cts.Token),cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            until=Environment.TickCount64+300_000;
            cts.CancelAfter(TimeSpan.FromMinutes(5));
            ShowCodes(radio.Name,radio.Password,server.Url,server.Pin,file==null?null:Path.GetFileName(file));
            Countdown();clock.Start();
            while(!server.Completed.IsCompleted){
                cts.Token.ThrowIfCancellationRequested();
                if(!radio.Valid())throw new GuestFailure("本次无线连接发生变化，已停止收发。");
                await Task.WhenAny(server.Completed,Task.Delay(650,cts.Token));
            }
            var result=await server.Completed;
            if(file==null){pending=server;unsaved=result;outcome="已接收，请另存。";}
            else outcome="已发出，请核对对方下载列表或点击保存。";
            if(started!=0)outcome+="  "+LargeTransfer.Size(result.Bytes)+LargeTransfer.Rate(result.Bytes,started);
            status.Text=outcome;
            // Let the final response and small transfer receipt reach the guest.
            try {await Task.Delay(3500,cts.Token);}catch(OperationCanceledException){}
        }catch(GuestFailure e){outcome=e.Message;}
        catch(OperationCanceledException){outcome="已取消或已到期。";}
        catch(IOException){outcome="无法读取文件或创建服务。请检查文件占用和剩余空间。";}
        catch(Exception){outcome="未建成独立的临时网络。请核对 Wi-Fi 开关、驱动和移动热点占用。";}
        finally{
            clock.Stop();end.IsEnabled=false;
            Heading("正在结束本次连接","正在关闭访客页和临时 Wi-Fi…");
            try{if(server!=null){if(pending!=null)await server.StopAsync();else await server.DisposeAsync();}}
            catch(Exception){uncertain=true;}
            await radio.DisposeAsync();
            uncertain|=!radio.Stopped;
            if(uncertain)outcome+="  退出状态未确认，请检查系统网络并重启万维。";
            session=null;
            if(pending!=null)ShowReceived(outcome);else Home(outcome);
            if(closeAfter&&pending==null)Close();
            closeAfter=false;
        }
    }

    private bool DiscardConfirmed()=>MessageBox.Show(this,"这份文件还未另存，放弃后会清除临时副本。","放弃本次接收？",
        MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;
    private async Task Discard(bool exit)
    {
        if(saving)return;
        saving=true;
        var old=pending;pending=null;unsaved=null;
        try{if(old!=null)await old.DisposeAsync();}
        catch(Exception){uncertain=true;}
        saving=false;
        if(exit){await Dispatcher.Yield();Close();}
        else Home(uncertain?"请检查无线连接再重启万维。":"已结束本次收发。");
    }
    private void ShowReceived(string note)
    {
        var item=unsaved!;
        Heading("文件已到达",note);
        page.Children.Add(HubUi.Label(item.Name,20,HubUi.Text,true,16));
        page.Children.Add(HubUi.Label($"{item.Bytes:N0} 字节    ·    SHA-256  {item.Hash}",14,HubUi.Blue,false,10));
        var save=HubUi.Action("另存到电脑",true);var drop=HubUi.Action("放弃本次接收");
        page.Children.Add(HubUi.Pair(save,drop));
        page.Children.Add(HubUi.Label("文件暂存到本次会话结束。请不要运行来自陌生人的文件。",14,HubUi.Warning,false,14));
        status.Text="";page.Children.Add(status);
        drop.Click+=async (_,_)=>{if(DiscardConfirmed())await Discard(false);};
        save.Click+=async (_,_)=>{
            if(saving||pending==null)return;
            var picker=new SaveFileDialog{Title="另存为新文件",FileName=item.Name,OverwritePrompt=false,AddExtension=false};
            if(picker.ShowDialog(this)!=true)return;
            saving=true;save.IsEnabled=drop.IsEnabled=false;
            try {
                var old=pending;
                await old.SaveAsync(picker.FileName,default);
                pending=null;unsaved=null;
                string msg="已另存文件，重新读取后的 SHA-256 一致。";
                try{await old.DisposeAsync();}catch(Exception){msg+="  临时副本的清理未确认。";}
                Home(msg);
            }catch(Exception){status.Text="未保存。请换用新文件名，检查剩余空间并重试。";}
            finally{saving=false;save.IsEnabled=drop.IsEnabled=true;}
        };
    }
}
