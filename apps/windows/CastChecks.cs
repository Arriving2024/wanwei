using System.Windows;
using System.Windows.Controls;
using System.Text.RegularExpressions;
namespace Wanwei;
internal static class CastChecks
{
    // Drives only a newly created offscreen window, its loopback-only sample and generated codes.
    // No activation of the default browser. The parent test consumes the URL over an anonymous pipe.
    internal static int RehearsalUi()
    {
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        int result=1;
        app.Startup+=async(_,_)=>{
            try{
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(85));
                Uri? opened=null;
                var win=new CastWindow(u=>opened=u);
                IEnumerable<FrameworkElement> Walk(DependencyObject parent){
                    foreach(var child in LogicalTreeHelper.GetChildren(parent).OfType<FrameworkElement>()){
                        yield return child;
                        foreach(var inner in Walk(child))yield return inner;
                    }
                }
                IEnumerable<TextBlock> Labels()=>Walk(win).OfType<TextBlock>();
                Button? Action(string label)=>Walk(win).OfType<Button>().FirstOrDefault(b=>b.Content?.ToString()==label);
                void Press(string label){
                    var button=Action(label)??throw new InvalidOperationException("Missing WPF action");
                    if(!button.IsEnabled)throw new InvalidOperationException("Disabled WPF action");
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));
                }
                async Task Until(Func<bool> predicate){
                    while(!predicate())await Task.Delay(65,timeout.Token);
                }
                foreach(var png in new[]{false,true}){
                    opened=null;
                    var modes=Walk(win).OfType<RadioButton>().ToArray();
                    modes[png?1:0].IsChecked=true;
                    Press("本机试投");
                    await Until(()=>Action("打开本机观看页")!=null);
                    if(opened!=null)throw new InvalidDataException("Browser launched without user request");
                    Press("打开本机观看页");
                    var shown=Walk(win).OfType<TextBox>().Single(t=>t.IsReadOnly).Text;
                    if(opened==null||opened.AbsoluteUri!=shown||opened.Host!="127.0.0.1"||opened.PathAndQuery!="/")
                        throw new InvalidDataException("Local preview target");
                    var pin=Labels().Select(t=>t.Text).Single(s=>Regex.IsMatch(s,@"^\d{4}  \d{4}$")).Replace(" ","");
                    Console.WriteLine($"LOCAL {(png?"PNG":"JPEG")} {shown} {pin}");
                    Console.Out.Flush();
                    await Until(()=>Labels().Any(t=>t.Text.StartsWith("已确认 ")));
                    if(png)Press("停止本机试投");
                    await Until(()=>Action("本机试投")!=null);
                    if(!Labels().Any(t=>t.Text.Contains("已确认 ")&&t.Text.Contains("本机试投已")))throw new InvalidDataException("Missing local status");
                    if(Labels().Any(t=>t.Text.Contains(pin))||Action("打开本机观看页")!=null)throw new InvalidDataException("Rehearsal controls retained");
                    Console.WriteLine("RELEASED");
                    Console.Out.Flush();
                }
                Press("本机试投");
                await Until(()=>Action("打开本机观看页")!=null);
                Press("停止本机试投");
                await Until(()=>Action("本机试投")!=null);
                if(Action("用动态测试图试投")?.IsEnabled!=true)throw new InvalidDataException("Uncertain shutdown");
                win.Close();
                result=0;
            }catch(Exception error){Console.Error.WriteLine("Rehearsal check: "+error.GetType().Name+" "+error.Message);}
            finally{app.Shutdown();}
        };
        app.Run();
        return result;
    }

    // No device or network capture. New generated frames, loopback endpoint and one guest for each encoding.
    internal static async Task TestAsync()
    {
        using var cut=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await using var jpeg=await CastServer.ChartAsync(false,true,cut.Token);
        await using var png=await CastServer.ChartAsync(true,true,cut.Token);
        await using var denied=await CastServer.ChartAsync(false,false,cut.Token);
        await using var attempts=await CastServer.ChartAsync(false,false,cut.Token);
        Console.WriteLine($"CHART {jpeg.Url} {jpeg.Pin} {png.Url} {png.Pin} {denied.Url} {denied.Pin} {attempts.Url} {attempts.Pin}");
        Console.Out.Flush();
        bool locked=false;
        try { await attempts.Finished.WaitAsync(cut.Token); }
        catch(GuestFailure){locked=true;}
        if(!locked)throw new InvalidDataException();
        bool refusal=false;
        try { await denied.Finished.WaitAsync(cut.Token); }
        catch(GuestFailure) {refusal=true;}
        if(!refusal)throw new InvalidDataException();
        foreach(var (name,server) in new[]{("JPEG",jpeg),("PNG",png)}){
            var summary=await server.Finished.WaitAsync(cut.Token);
            if(summary.Frames<15||summary.Bytes<=0||summary.ElapsedMs<=0)throw new InvalidDataException();
            Console.WriteLine($"PASS {name} frames={summary.Frames} bytes={summary.Bytes} fps={summary.Fps:F2} last_draw_ack_ms={summary.LastAckMs} slow_frames={summary.SlowFrames}");
        }
    }
}
