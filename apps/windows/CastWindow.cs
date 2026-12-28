using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Windows.Graphics.Capture;

namespace Wanwei;

internal sealed class CastWindow:Window
{
    private readonly StackPanel page=new(){Margin=new(26,24,26,25)};
    private readonly TextBlock status=HubUi.Label("",15,HubUi.Accent,true,12);
    private readonly Button stop=HubUi.Action("停止投屏并关闭临时网络");
    private CancellationTokenSource? owner;
    private bool selecting,closeAfter,uncertain;
    private CastServer.Statistics? stats;
    private bool streaming;
    private long startTime;
    private readonly Action<Uri> openLocal;
    internal CastWindow(Action<Uri>? openBrowser=null)
    {
        openLocal=openBrowser??OpenBrowser;
        HubUi.WindowStyle(this,"万维  ·  附近投屏",920,755);
        Content=HubUi.Scroll(page);
        stop.Click+=(_,_)=>Cancel();
        Closing+=(_,e)=>{
            if(selecting){e.Cancel=true;return;}
            if(owner!=null){e.Cancel=true;closeAfter=true;Cancel();}
        };
        Home("");
    }
    private static void OpenBrowser(Uri url)
    {
        using var browser=Process.Start(new ProcessStartInfo(url.AbsoluteUri){UseShellExecute=true});
    }
    private void Cancel(){
        if(owner==null)return;
        stop.IsEnabled=false;
        status.Text="正在停止并释放本次连接…";
        owner.Cancel();
    }
    private void TitleBlock(string title,string caption){
        page.Children.Clear();
        page.Children.Add(HubUi.Label("万维    /    投屏实验",15,HubUi.Accent,true));
        page.Children.Add(HubUi.Label(title,28,null,true,12));
        page.Children.Add(HubUi.Label(caption,15,HubUi.Muted,false,5));
        ((ScrollViewer)Content).ScrollToTop();
    }
    private static RadioButton Option(string text,bool initial) => new(){
        Content=text,GroupName="mode",IsChecked=initial,Foreground=HubUi.Text,FontSize=15,Margin=new(0,11,0,4)};
    private void Home(string note)
    {
        TitleBlock("把电脑画面送到身边的屏幕","对方使用浏览器，无需安装万维。请先用测试图试连，再选择要分享的窗口。");
        var mode=new StackPanel();
        var fast=Option("流畅优先   ·   JPEG，最高 1280 × 720，目标 30 帧/秒",true);
        var sharp=Option("文字优先   ·   PNG，原始像素尺寸，目标 10 帧/秒",false);
        mode.Children.Add(HubUi.Label("选择画面模式",18,null,true));
        mode.Children.Add(fast);mode.Children.Add(sharp);
        mode.Children.Add(HubUi.Label("选择窗口时请关闭其中的敏感通知。接收端没有控制权限，音频和剪贴板不会共享。会话最长 30 分钟。",14,HubUi.Muted,false,10));
        page.Children.Add(HubUi.Box(mode,14,19));
        var local=new DockPanel();
        var rehearsal=HubUi.Action("本机试投",true,0);
        rehearsal.VerticalAlignment=VerticalAlignment.Center;
        rehearsal.IsEnabled=!uncertain;
        rehearsal.Click+=async(_,_)=>{
            if(owner==null&&!selecting&&!uncertain)await Rehearse(sharp.IsChecked==true);
        };
        DockPanel.SetDock(rehearsal,Dock.Right);local.Children.Add(rehearsal);
        var info=new StackPanel {Margin=new(0,0,12,0)};
        info.Children.Add(HubUi.Label("没有第二台设备？",17,null,true));
        info.Children.Add(HubUi.Label("用这台电脑的浏览器观看动态测试图。不会换网，也不会采集桌面。",14,HubUi.Muted,false,4));
        local.Children.Add(info);
        page.Children.Add(HubUi.Box(local,14,17));
        page.Children.Add(HubUi.Label("投到另一台设备",18,null,true,20));
        page.Children.Add(HubUi.Label("电脑会创建临时 Wi-Fi，可能中断当前上网或远程操作。仅有无线链路保护，未做应用层端到端加密。",15,HubUi.Warning,false,5));
        var aware=new CheckBox{
            Content="仅向身边可信设备展示非敏感内容，已了解网络切换风险",
            Foreground=HubUi.Text,Margin=new(0,15,0,6)};
        page.Children.Add(aware);
        var chart=HubUi.Action("用动态测试图试投");
        var pick=HubUi.Action("从系统选择窗口投屏",true);
        pick.IsEnabled=chart.IsEnabled=!uncertain;
        async Task Go(bool useChart)
        {
            if(owner!=null||selecting||uncertain)return;
            if(aware.IsChecked!=true){status.Text="请先核对临时网络和画面分享提示。";return;}
            GraphicsCaptureItem? item=null;
            try{
                if(!useChart){
                    selecting=true;
                    if(!GraphicsCaptureSession.IsSupported()){status.Text="本机暂不支持系统画面采集，请用动态测试图。";return;}
                    var picker=new GraphicsCapturePicker();
                    WinRT.Interop.InitializeWithWindow.Initialize(picker,new WindowInteropHelper(this).Handle);
                    item=await picker.PickSingleItemAsync();
                    if(item==null){status.Text="已取消选择。未建网，未采集画面。";return;}
                    if(MessageBox.Show(this,"请只分享非敏感内容。若选中了整个显示器，接收端能看到该屏幕上的所有窗口和通知。\n\n已选择   "+item.DisplayName+
                        "\n\n对方输入投屏码后，还需在这台电脑上确认。","确认分享范围",MessageBoxButton.OKCancel,MessageBoxImage.Information,MessageBoxResult.Cancel)!=MessageBoxResult.OK){
                        status.Text="已取消。未建网，未采集画面。";return;
                    }
                }
            }catch{status.Text="系统未能打开画面选择器。请检查系统权限或先试测试图。";return;}
            finally{selecting=false;}
            await Start(item,sharp.IsChecked==true);
        }
        chart.Click+=async(_,_)=>await Go(true);
        pick.Click+=async(_,_)=>await Go(false);
        page.Children.Add(HubUi.Pair(chart,pick));
        status.Text=note;
        page.Children.Add(status);
    }

    private async Task Rehearse(bool png)
    {
        using var life=new CancellationTokenSource(TimeSpan.FromMinutes(5));
        owner=life;streaming=false;stats=null;
        stop.IsEnabled=true;
        stop.Content="停止本机试投";
        TitleBlock("本机试投","浏览器只会收到动态测试图。无需联网，试投最长 5 分钟。");
        status.Text="正在准备生成测试图…";
        page.Children.Add(status);
        page.Children.Add(stop);
        var note="";
        CastServer? preview=null;
        var progress=new Progress<CastServer.Statistics>(s=>{
            if(owner!=life||life.IsCancellationRequested)return;
            if(!streaming){
                streaming=true;
                TitleBlock("正在本机试投","测试图来自万维，未采集桌面。帧回执时间包含浏览器解码和绘制等待，不能用来推算无线延迟。");
                page.Children.Add(status);
                page.Children.Add(stop);
            }
            stats=s;status.Text=Summary(s);
        });
        try{
            preview=await CastServer.ChartAsync(png,true,life.Token,progress);
            life.Token.ThrowIfCancellationRequested();
            var url=new Uri(preview.Url);
            if(url.Scheme!="http"||url.Host!="127.0.0.1"||url.Port<1024||url.PathAndQuery!="/"||url.Fragment!=""||url.UserInfo!="")
                throw new InvalidOperationException();
            TitleBlock("本机试投","只在本机浏览器展示万维生成的动态测试图。请在 5 分钟内体验，随时可以停止。");
            var code=new StackPanel();
            code.Children.Add(HubUi.Label("01    记住这组投屏码",16,HubUi.Accent,true));
            code.Children.Add(HubUi.Label(preview.Pin[..4]+"  "+preview.Pin[4..],36,null,true,4));
            code.Children.Add(HubUi.Label("02    打开观看页，填入上面的 8 位数字",16,HubUi.Accent,true,18));
            var address=new TextBox{IsReadOnly=true,Text=url.AbsoluteUri};
            HubUi.Field(address,"本机观看地址");
            code.Children.Add(address);
            var open=HubUi.Action("打开本机观看页",true);
            open.Click+=(_,_)=>{
                if(owner!=life||life.IsCancellationRequested||streaming)return;
                try{
                    openLocal(url);
                    status.Text="请在浏览器填入投屏码。若浏览器没有打开，可手动复制上方地址。";
                }catch{status.Text="未能打开默认浏览器，请复制上方本机地址到浏览器。";}
            };
            code.Children.Add(open);
            page.Children.Add(HubUi.Box(code,19,22));
            status.Text=(png?"PNG":"JPEG")+"   ·   仅限此电脑访问，不切换 Wi-Fi。";
            page.Children.Add(status);
            page.Children.Add(stop);
            stats=await preview.Finished.WaitAsync(life.Token);
            note="本机试投已完成。";
        }catch(OperationCanceledException){note="本机试投已停止或到期。";}
        catch(GuestFailure e){note=e.Message;}
        catch{note="无法完成本机试投。请关闭观看页并重试。";}
        finally {
            life.Cancel();
            TitleBlock("正在停止","正在关闭本机观看页连接…");
            try{if(preview!=null)await preview.DisposeAsync();}catch{uncertain=true;}
            if(stats!=null)note+="\n"+Summary(stats);
            if(uncertain)note+="\n未确认本机连接已关闭，请重启万维。";
            owner=null;streaming=false;
            stop.Content="停止投屏并关闭临时网络";
            Home(note);
            if(closeAfter)Close();
        }
    }

    private async Task<bool> Confirm(CancellationToken token,bool chart)
    {
        return await Dispatcher.InvokeAsync(()=>{
            if(!IsVisible||token.IsCancellationRequested||owner is not {IsCancellationRequested:false})return false;
            bool accepted=false;
            var dialog=new Window{Owner=this,ShowInTaskbar=false,ResizeMode=ResizeMode.NoResize};
            HubUi.WindowStyle(dialog,"万维 · 确认观看",530,330);
            dialog.MinHeight=260;dialog.Height=315;
            var box=new StackPanel{Margin=new(24)};
            box.Children.Add(HubUi.Label("允许这台设备观看？",23,null,true));
            box.Children.Add(HubUi.Label(chart?"只发送生成的测试图，不采集桌面。":"将采集你刚刚选定的系统画面。请确认只有在场的接收人知道投屏码。",15,HubUi.Muted,false,10));
            box.Children.Add(HubUi.Label("45 秒内未确认将拒绝。可随时点停止。",14,HubUi.Warning,false,8));
            var no=HubUi.Action("拒绝");var yes=HubUi.Action("开始投屏",true);
            box.Children.Add(HubUi.Pair(no,yes));dialog.Content=box;
            no.Click+=(_,_)=>dialog.Close();
            yes.Click+=(_,_)=>{accepted=true;dialog.Close();};
            using var reg=token.Register(()=>Dispatcher.BeginInvoke(new Action(()=>{if(dialog.IsVisible)dialog.Close();})));
            dialog.ShowDialog();
            if(!accepted||token.IsCancellationRequested||owner is not {IsCancellationRequested:false})return false;
            owner.CancelAfter(TimeSpan.FromMinutes(30));
            startTime=Environment.TickCount64;streaming=true;
            TitleBlock("正在投屏",chart?"仅发送动态测试图，没有采集桌面。":"仅发送你在系统中选择的画面。结束后接收页会清除画面。");
            status.Text="正在等待接收端确认…";
            page.Children.Add(status);page.Children.Add(stop);
            page.Children.Add(HubUi.Label("帧回执包含发送端限速、读取、编码、传输与浏览器绘制确认，不等于屏幕实际显示延迟。",14,HubUi.Muted,false,14));
            return true;
        });
    }
    private static string Summary(CastServer.Statistics s)=>$"已确认 {s.Frames} 帧   ·   平均 {s.Fps:F1} 帧/秒   ·   最近回执 {s.LastAckMs} ms   ·   {LargeTransfer.Size(s.Bytes)}";
    private async Task Start(GraphicsCaptureItem? item,bool png)
    {
        using var life=new CancellationTokenSource(TimeSpan.FromMinutes(5));
        owner=life;streaming=false;stats=null;
        stop.IsEnabled=true;
        TitleBlock("正在创建独立网络",item==null?"使用万维生成的测试图。":"只有双方确认后才会启动画面采集。");
        status.Text="正在检查电脑无线功能…";
        page.Children.Add(status);page.Children.Add(stop);
        var radio=new GuestRadio();
        string note="";
        CastServer? server=null;
        var progress=new Progress<CastServer.Statistics>(s=>{
            if(owner==life&&!life.IsCancellationRequested&&streaming){
                stats=s;
                var remaining=Math.Max(0,1800-(Environment.TickCount64-startTime)/1000);
                status.Text=Summary(s)+$"\n本轮剩余   {remaining/60:D2} 分 {remaining%60:D2} 秒";
            }
        });
        try{
            await Task.Run(()=>radio.StartAsync(life.Token),life.Token);
            server=await Task.Run(()=>CastServer.OpenAsync(radio,t=>Confirm(t,item==null),
                ()=>new CastSource(item,png),progress,life.Token),life.Token);
            life.Token.ThrowIfCancellationRequested();
            TitleBlock("等待接收设备","在 5 分钟内扫码连接，然后请在电脑上确认。仅限一台设备。");
            page.Children.Add(HubUi.Pair(
                GuestWindow.Step("01   加入临时 Wi-Fi",$"WIFI:T:WPA;S:{radio.Name};P:{radio.Password};;",radio.Name,"密码   "+radio.Password),
                GuestWindow.Step("02   打开观看页",server.Url,server.Url,"投屏码   "+server.Pin[..4]+"  "+server.Pin[4..])));
            status.Text=(item==null?"动态测试图":"系统选择的画面")+(png?"   ·   PNG":"   ·   JPEG");
            page.Children.Add(status);page.Children.Add(stop);
            while(!server.Finished.IsCompleted){
                life.Token.ThrowIfCancellationRequested();
                if(!radio.Valid())throw new GuestFailure("无线连接发生变化，投屏已停止。");
                await Task.WhenAny(server.Finished,Task.Delay(650,life.Token));
            }
            stats=await server.Finished;
            note="观看已结束。";
        }catch(OperationCanceledException){note="投屏已取消或到期。";}
        catch(GuestFailure failure){note=failure.Message;}
        catch{note="未能完成投屏。请检查所选窗口是否仍然打开，以及无线网卡和系统权限。";}
        finally {
            streaming=false;
            TitleBlock("正在停止","等待画面和临时网络释放…");
            try{if(server!=null)await server.DisposeAsync();}catch{uncertain=true;}
            await radio.DisposeAsync();uncertain|=!radio.Stopped;
            if(stats!=null)note+="\n"+Summary(stats);
            if(uncertain)note+="\n请检查临时网络是否已关闭。重启万维前暂不再次建网。";
            owner=null;
            Home(note);
            if(closeAfter)Close();
        }
    }
}
