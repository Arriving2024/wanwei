using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Wanwei;

internal sealed class InboxWindow : Window
{
    private readonly PasswordBox token=new(){MaxLength=4096,MinWidth=180};
    private readonly Button connect=HubUi.Action("连接",true,0), example=HubUi.Action("离线体验",false,0),
        disconnect=HubUi.Action("断开并清空",false,0), refresh=HubUi.Action("刷新",false,0),
        send=HubUi.Action("核对后发送",true,0);
    private readonly TextBox draft=new() {MaxLength=2000,MinHeight=46};
    private readonly TextBox filter=new() {MaxLength=120};
    private readonly TextBlock status=HubUi.Label("未连接。令牌仅限本次使用，不写入文件。",14,HubUi.Accent,true,10);
    private readonly TextBlock title=HubUi.Label("先选择会话",18,null,true);
    private readonly StackPanel contacts=new(), lines=new();
    private readonly ScrollViewer flow;
    private readonly List<InboxClient.Chat> chats=[];
    private readonly Dictionary<string,List<InboxClient.Line>> demo=[];
    private InboxClient.Chat? chosen;
    private InboxClient? live;
    private bool offline;
    private bool busy;
    private int epoch;
    private CancellationTokenSource requests=new();

    internal InboxWindow()
    {
        HubUi.WindowStyle(this,"万维  ·  消息中转",990,790);
        var page=new Grid{Margin=new(25,18,25,20)};
        page.RowDefinitions.Add(new(){Height=GridLength.Auto});
        page.RowDefinitions.Add(new(){Height=new(1,GridUnitType.Star)});
        var head=new StackPanel();
        head.Children.Add(HubUi.Label("一个收件箱",26,null,true));
        head.Children.Add(HubUi.Label("个人连接   /   先在本机 Beeper Desktop 的 Settings → Integrations 中创建访问令牌。只连接 127.0.0.1 的 23373 端口。",14,HubUi.Muted,false,6));
        var row=new DockPanel{Margin=new(0,14,0,0)};
        HubUi.Field(token,"Beeper Desktop 访问令牌");token.Margin=new(0,0,6,0);
        foreach(var b in new[]{disconnect,example,connect}){
            DockPanel.SetDock(b,Dock.Right);b.Margin=new(8,0,0,0);row.Children.Add(b);
        }
        row.Children.Add(token);head.Children.Add(row);head.Children.Add(status);page.Children.Add(head);
        var left=new DockPanel();
        var search=new StackPanel();
        search.Children.Add(HubUi.Label("会话  ·  筛选平台或名称",14,HubUi.Muted,true));
        HubUi.Field(filter,"筛选平台或名称");search.Children.Add(filter);
        DockPanel.SetDock(search,Dock.Top);left.Children.Add(search);
        left.Children.Add(HubUi.Scroll(contacts));

        var right=new DockPanel();
        var top=new DockPanel();
        DockPanel.SetDock(refresh,Dock.Right);top.Children.Add(refresh);
        title.VerticalAlignment=VerticalAlignment.Center;top.Children.Add(title);
        DockPanel.SetDock(top,Dock.Top);right.Children.Add(top);
        var bottom=new DockPanel{Margin=new(0,10,0,0)};
        HubUi.Field(draft,"文字回复");draft.Margin=new(0,0,10,0);
        DockPanel.SetDock(send,Dock.Right);bottom.Children.Add(send);bottom.Children.Add(draft);
        DockPanel.SetDock(bottom,Dock.Bottom);right.Children.Add(bottom);
        flow=HubUi.Scroll(lines);right.Children.Add(flow);
        lines.Children.Add(HubUi.Label("这里会显示选中会话的最近消息。\n\n没有 Beeper 时，点「离线体验」试用虚构会话。不会发送真实消息。",16,HubUi.Muted,false,28));
        var cols=HubUi.Pair(HubUi.Box(left,15,17),HubUi.Box(right,15,20),.87,1.6);
        Grid.SetRow(cols,1);page.Children.Add(cols);
        Content=page;
        connect.Click+=async (_,_)=>await LoadAsync();
        refresh.Click+=async (_,_)=>{if (chosen!=null) await ViewAsync(chosen);else if(live!=null) await LoadAsync();};
        disconnect.Click+=(_,_)=>Reset();
        example.Click+=(_,_)=>Examples();
        send.Click+=async (_,_)=>await SubmitAsync();
        filter.TextChanged+=(_,_)=>ShowContacts();
        Closed+=(_,_)=>{Reset();requests.Dispose();};
        Update();
    }

    private void Update()
    {
        bool connected=live!=null||offline;
        token.IsEnabled=!busy&&!connected;connect.IsEnabled=token.IsEnabled;example.IsEnabled=token.IsEnabled;
        disconnect.IsEnabled=connected||busy;refresh.IsEnabled=connected&&!busy;
        contacts.IsEnabled=!busy;filter.IsEnabled=!busy&&connected;
        draft.IsEnabled=chosen is {Merged:false}&&!busy;
        send.IsEnabled=draft.IsEnabled;
        send.Content=offline?"仅添加到示例":"核对后发送";
    }
    private void Reset()
    {
        epoch++;
        requests.Cancel();requests.Dispose();requests=new();
        live?.Dispose();live=null;offline=false;busy=false;
        chosen=null;token.Clear();draft.Clear();chats.Clear();demo.Clear();filter.Clear();
        contacts.Children.Clear();lines.Children.Clear();
        title.Text="先选择会话";status.Text="已断开，本次消息和访问令牌不再保留。";
        Update();
    }
    private void Examples()
    {
        Reset();offline=true;
        chats.AddRange([new("demo1","林晓","Telegram",false,false),new("demo2","周末影像小组","微信",true,false),new("demo3","June","Instagram",false,false)]);
        demo["demo1"]=[new("林晓","这周的拍摄素材带来了吗？","",false)];
        demo["demo2"]=[new("阿岚","一会儿碰面，用万维把原片传一下。","",false)];
        demo["demo3"]=[new("June","这张照片的颜色很好看。","",false)];
        status.Text="离线体验   ·   以下均为虚构对话。示例回复只在当前页面显示。";
        ShowContacts();Update(); _=ViewAsync(chats[0]);
    }
    private async Task LoadAsync()
    {
        if (busy||offline)return;
        int g=epoch;
        try {
            busy=true;Update();
            if(live==null){
                try{live=new InboxClient(token.Password.Trim());}
                finally{token.Clear();}
            }
            status.Text="正在读取本机 Beeper 的最近会话…";
            var results=await live.ChatsAsync(requests.Token);
            if(epoch!=g)return;
            chats.Clear();chats.AddRange(results);
            status.Text=$"个人连接   ·   已读取 {chats.Count} 条会话，最多 50 条。仅在你确认后发送。";
            chosen=null;lines.Children.Clear();ShowContacts();
        }catch(Exception e) {
            if(epoch==g){
                Reset();
                status.Text=e switch {
                    ArgumentException=>"请粘贴 Beeper 访问令牌。请勿填写微信或其他平台的登录密码。",
                    HttpRequestException{StatusCode:HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden}=>"令牌未通过。请核对本机授权及读取范围。",
                    _=>"无法读取会话。请检查本机 Beeper Desktop 是否已运行，并开启 Desktop API。"
                };
            }
        }finally{ if(epoch==g){busy=false;Update();} }
    }
    private void ShowContacts()
    {
        contacts.Children.Clear();
        var query=filter.Text.Trim();
        foreach(var chat in chats.Where(c=>c.ToString().Contains(query,StringComparison.CurrentCultureIgnoreCase))){
            var b=HubUi.Action(chat.Network+"    /    "+(chat.Merged?"合并":chat.Group?"群聊或其他":"私聊")+"\n"+chat.Title,chat==chosen,8);
            b.Content=new TextBlock{Text=(string)b.Content,TextTrimming=TextTrimming.CharacterEllipsis, MaxWidth=205,LineHeight=24};
            b.Click+=async (_,_)=>await ViewAsync(chat);
            contacts.Children.Add(b);
        }
        if(contacts.Children.Count==0&&(offline||live!=null))contacts.Children.Add(HubUi.Label("没有符合条件的会话",14,HubUi.Muted,false,12));
    }
    private void Display(IEnumerable<InboxClient.Line> data)
    {
        lines.Children.Clear();
        foreach(var item in data){
            var block=new StackPanel();
            block.Children.Add(HubUi.Label(item.From,13,item.Mine?HubUi.Accent:HubUi.Blue,true));
            block.Children.Add(HubUi.Label(item.Text,16,null,false,3));
            var box=HubUi.Box(block,12,13);box.Background=HubUi.Paper;
            lines.Children.Add(box);
        }
        if(lines.Children.Count==0)lines.Children.Add(HubUi.Label("暂无消息",15,HubUi.Muted,false,15));
        flow.ScrollToEnd();
    }
    private async Task ViewAsync(InboxClient.Chat c)
    {
        if(busy)return;
        int g=epoch;
        try{
            busy=true;
            if(chosen!=c)draft.Clear();
            chosen=c;title.Text=c.ToString();lines.Children.Clear();ShowContacts();Update();
            if(offline){Display(demo[c.Id]);return;}
            status.Text="正在读取选中会话…";
            var data=await live!.LinesAsync(c,requests.Token);
            if(epoch!=g)return;
            Display(data);
            status.Text=c.Merged?"合并会话仅供查看。请用原客户端核对回复渠道。":"已读取最近消息，最多 30 条。回复前请核对平台、会话和内容。";
        }catch(Exception){if(epoch==g){chosen=null;status.Text="消息读取失败，请检查权限并重新选取会话。";}}
        finally{if(epoch==g){busy=false;Update();}}
    }
    private async Task SubmitAsync()
    {
        var target=chosen;
        var text=draft.Text.Trim();
        if(busy||target==null||target.Merged||text.Length==0)return;
        if(offline){
            demo[target.Id].Add(new("我",text,"",true));draft.Clear();Display(demo[target.Id]);return;
        }
        if(MessageBox.Show(this,"确认发送给以下会话？\n\n"+target+"\n\n"+text,"万维 · 发送真实消息",
            MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        int g=epoch;
        try{
            busy=true;Update();
            status.Text="正在提交一次…";
            await live!.SendAsync(target,text,requests.Token);
            if(epoch!=g)return;
            draft.Clear();
            status.Text="已提交给 Beeper。尚未确认送达，请刷新消息。";
        }catch(Exception){if(epoch==g)status.Text="未能确认提交结果，请先刷新核对。不会自动重发。";}
        finally{if(epoch==g){busy=false;Update();send.IsEnabled=false;draft.IsEnabled=false;}}
    }
}
