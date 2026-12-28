using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Wanwei;

internal static class HubUi
{
    internal static SolidColorBrush Color(string hex) => new((Color)ColorConverter.ConvertFromString(hex));
    internal static readonly Brush Paper=Color("#0E141D"), Panel=Color("#1A2431"), Soft=Color("#2A3A4D"),
        Accent=Color("#81EDD0"), Blue=Color("#96CCFF"), Muted=Color("#B5C4D6"), Text=Color("#F5F7FB"),
        Warning=Color("#FFC78B"), Ink=Color("#102923");
    internal static void WindowStyle(Window w, string name, double width=960, double height=724)
    {
        w.Title=name;
        w.Width=width; w.Height=height;
        w.MinHeight=550; w.MinWidth=Math.Min(width,740);
        w.WindowStartupLocation=WindowStartupLocation.CenterScreen;
        w.FontFamily=new("Microsoft YaHei UI, Segoe UI"); w.FontSize=15;
        w.Background=Paper; w.Foreground=Text;
        w.UseLayoutRounding=true;
    }
    internal static TextBlock Label(string text,double size=15,Brush? brush=null,bool bold=false,double top=0)
        => new() {
            Text=text,FontSize=size,Foreground=brush??Text,
            FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,
            TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,top,0,0),
            LineHeight=Math.Ceiling(size*1.52)
        };
    internal static Button Action(string label,bool primary=false,double top=12)
    {
        var b=new Button {
            Content=label,Background=primary?Accent:Soft,Foreground=primary?Ink:Text,
            FontSize=15,FontWeight=FontWeights.SemiBold,Padding=new Thickness(18,11,18,11),
            MinHeight=44,Margin=new Thickness(0,top,0,0),Cursor=System.Windows.Input.Cursors.Hand
        };
        var border=new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty,new CornerRadius(11));
        border.SetValue(Border.BackgroundProperty,new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.PaddingProperty,new TemplateBindingExtension(Control.PaddingProperty));
        var content=new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);
        content.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        border.AppendChild(content);
        var t=new ControlTemplate(typeof(Button)){VisualTree=border};
        foreach(var (prop,val,opacity) in new[]{(UIElement.IsMouseOverProperty,true,.89),(Button.IsPressedProperty,true,.68),(UIElement.IsEnabledProperty,false,.42)}) {
            var trigger=new Trigger {Property=prop,Value=val};
            trigger.Setters.Add(new Setter(UIElement.OpacityProperty,opacity)); t.Triggers.Add(trigger);
        }
        b.Template=t;
        return b;
    }
    internal static void Field(Control field,string label)
    {
        field.Background=Paper; field.Foreground=Text; field.FontSize=15;
        field.BorderBrush=Color("#45586B"); field.BorderThickness=new(1);
        field.Margin=new(0,6,0,4); field.Padding=new(10,8,10,8);
        field.VerticalContentAlignment=VerticalAlignment.Center;
        if (field is TextBox t) { t.CaretBrush=Accent; t.IsUndoEnabled=false; }
        if (field is PasswordBox p) p.CaretBrush=Accent;
        AutomationProperties.SetName(field,label);
    }
    internal static Border Box(UIElement content,int top=0,int padding=24) => new() {
        Background=Panel,CornerRadius=new(20),Padding=new(padding),
        Margin=new(0,top,0,0),Child=content,BorderBrush=Color("#28384A"),BorderThickness=new(1)
    };
    internal static ScrollViewer Scroll(UIElement body) => new() {
        Content=body, VerticalScrollBarVisibility=ScrollBarVisibility.Auto, HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled
    };
    internal static Grid Pair(UIElement a, UIElement b, double left=1, double right=1, int gap=16)
    {
        var g=new Grid();
        g.ColumnDefinitions.Add(new(){Width=new(left,GridUnitType.Star)});
        g.ColumnDefinitions.Add(new(){Width=new(gap)});
        g.ColumnDefinitions.Add(new(){Width=new(right,GridUnitType.Star)});
        g.Children.Add(a); Grid.SetColumn(b,2); g.Children.Add(b);return g;
    }
    internal static void Render(Window window,string path)
    {
        var view=(FrameworkElement)window.Content;
        int w=(int)window.Width-12,h=(int)window.Height-36;
        view.Measure(new(w,h));view.Arrange(new Rect(0,0,w,h));view.UpdateLayout();
        var canvas=new DrawingVisual();
        using(var ctx=canvas.RenderOpen()) {
            ctx.DrawRectangle(window.Background,null,new Rect(0,0,w,h));
            ctx.DrawRectangle(new VisualBrush(view) {
                ViewboxUnits=BrushMappingMode.Absolute,Viewbox=new Rect(-view.Margin.Left,-view.Margin.Top,w,h)
            },null,new Rect(0,0,w,h));
        }
        var bitmap=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
        bitmap.Render(canvas);
        var enc=new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bitmap));
        using var file=File.Create(path);
        enc.Save(file);
    }
}

internal sealed class HubWindow : Window
{
    internal HubWindow(string reports)
    {
        HubUi.WindowStyle(this,"万维  ·  个人预览版",1000,850);
        var page=new StackPanel{Margin=new(32,20,32,20)};
        var header=new DockPanel();
        var mark=new System.Windows.Shapes.Path{
            Data=Geometry.Parse("M 3 14 L 13 34 L 20 22 L 27 34 L 37 14 M 10 9 L 20 3 L 30 9"),
            Stroke=HubUi.Accent, StrokeThickness=3.5, StrokeStartLineCap=PenLineCap.Round,
            StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round, Margin=new(0,0,15,0)
        };
        header.Children.Add(mark);
        var brand=HubUi.Label("万维     /     WANWEI",17,HubUi.Accent,true,4);
        header.Children.Add(brand);
        var version=HubUi.Label(Program.Version+"   ·   Windows",14,HubUi.Muted,false,5);
        version.HorizontalAlignment=HorizontalAlignment.Right;header.Children.Add(version);
        page.Children.Add(header);
        page.Children.Add(HubUi.Label("文件、投屏与消息",32,null,true,16));
        page.Children.Add(HubUi.Label("附近设备可以直接连接。打开消息中转前，万维不会访问聊天服务。",16,HubUi.Muted,false,4));

        Border Tile(string markText,string title,string description,string action,bool primary,Func<Window> launch)
        {
            var column=new StackPanel();
            column.Children.Add(HubUi.Label(markText,13,primary?HubUi.Accent:HubUi.Blue,true));
            column.Children.Add(HubUi.Label(title,23,null,true,12));
            var desc=HubUi.Label(description,15,HubUi.Muted,false,8);
            desc.MinHeight=56;column.Children.Add(desc);
            var open=HubUi.Action(action,primary);
            open.Click+=(_,_)=>{
                try {
                    var child=launch(); child.Owner=this; child.ShowDialog();
                } catch (Exception) {
                    MessageBox.Show(this,"页面启动失败，请确认安装包已完整解压，再重新打开万维。","万维",MessageBoxButton.OK,MessageBoxImage.Warning);
                }
            };
            column.Children.Add(open);
            return HubUi.Box(column,18,20);
        }
        page.Children.Add(HubUi.Pair(
            Tile("01     附近收发","和安卓手机互传","在手机上选择发送或接收，电脑按提示加入临时 Wi-Fi。无需共同路由器，支持多 GiB 大文件。","连接手机",true,()=>new PocketWindow()),
            Tile("02     消息中转","把会话放在一起","通过这台电脑上的 Beeper 读取会话和手动回复。也可以先用虚构对话离线体验。","打开收件箱",false,()=>new InboxWindow())
        ));
        var visitors=new DockPanel();
        var share=HubUi.Action("让对方扫码",true,0);
        share.VerticalAlignment=VerticalAlignment.Center;
        share.Click+=(_,_)=>{
            try { new GuestWindow(){Owner=this}.ShowDialog(); }
            catch(Exception){MessageBox.Show(this,"打开失败，请检查便携包是否完整。","万维");}
        };
        DockPanel.SetDock(share,Dock.Right); visitors.Children.Add(share);
        var hint=new StackPanel{Margin=new(0,0,12,0)};
        hint.Children.Add(HubUi.Label("对方没装万维？",17,null,true));
        hint.Children.Add(HubUi.Label("电脑建临时 Wi-Fi，iPhone、iPad、安卓和其他电脑用浏览器收发。",14,HubUi.Muted,false,4));
        visitors.Children.Add(hint);
        page.Children.Add(HubUi.Box(visitors,16,16));
        var broadcast=new DockPanel();
        var cast=HubUi.Action("开始投屏",true,0);
        cast.VerticalAlignment=VerticalAlignment.Center;
        cast.Click+=(_,_)=>{try{new CastWindow {Owner=this}.ShowDialog();}catch{MessageBox.Show(this,"当前系统无法打开投屏，请检查运行环境。","万维");}};
        DockPanel.SetDock(cast,Dock.Right);broadcast.Children.Add(cast);
        var castHelp=new StackPanel {Margin=new(0,0,12,0)};
        castHelp.Children.Add(HubUi.Label("附近投屏   ·   实验",17,null,true));
        castHelp.Children.Add(HubUi.Label("选择电脑窗口或测试图。对方扫码，用浏览器观看。",14,HubUi.Muted,false,4));
        broadcast.Children.Add(castHelp);
        page.Children.Add(HubUi.Box(broadcast,14,16));
        var diagnostics=new DockPanel();
        var modes=HubUi.Action("检查链路",false,0);
        modes.VerticalAlignment=VerticalAlignment.Center;
        modes.Click+=(_,_)=>new RadioWindow {Owner=this}.ShowDialog();
        DockPanel.SetDock(modes,Dock.Right);diagnostics.Children.Add(modes);
        var links=new StackPanel{Margin=new(0,0,12,0)};
        links.Children.Add(HubUi.Label("Wi-Fi 7 多链路",17,null,true));
        links.Children.Add(HubUi.Label("读取当前无线连接的 MLO 状态和每条链路的频率。",14,HubUi.Muted,false,4));
        diagnostics.Children.Add(links);
        page.Children.Add(HubUi.Box(diagnostics,14,16));
        var legacy=new DockPanel();
        var labs=HubUi.Action("打开实验室",false,0); labs.VerticalAlignment=VerticalAlignment.Center;
        labs.Click+=(_,_)=>{
            try { new MainWindow(reports){Owner=this}.ShowDialog(); }
            catch(Exception) { MessageBox.Show(this,"实验室启动失败，请检查本地报告目录和系统权限。","万维"); }
        };
        DockPanel.SetDock(labs,Dock.Right);legacy.Children.Add(labs);
        var expl=new StackPanel{Margin=new(0,0,16,0)};
        expl.Children.Add(HubUi.Label("直连实验室",17,null,true));
        expl.Children.Add(HubUi.Label("保留原有 Wi-Fi Direct、双向认证测试文件和无线诊断。",14,HubUi.Muted,false,4));
        legacy.Children.Add(expl);
        page.Children.Add(HubUi.Box(legacy,14,16));
        Content=HubUi.Scroll(page);
    }
}
