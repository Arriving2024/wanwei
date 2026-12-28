using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Wanwei;

/// <summary>Personal, explicit connection. Never use a system proxy or follow a redirect with the user's token.</summary>
internal sealed class InboxClient : IDisposable
{
    internal sealed record Chat(string Id, string Title, string Network, bool Group, bool Merged)
    {
        public override string ToString() => Network + "    /    " + Title + (Merged ? "    [合并]" : Group ? "    [群聊或其他]" : "");
    }
    internal sealed record Line(string From,string Text,string Time,bool Mine);
    private readonly HttpClient client;
    internal static readonly Uri Desktop = new("http://127.0.0.1:23373/");

    internal InboxClient(string token) : this(token,new SocketsHttpHandler {
        AllowAutoRedirect = false, UseProxy = false, UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(4), MaxResponseHeadersLength=24
    }) {}

    internal InboxClient(string token, HttpMessageHandler handler)
    {
        if (token.Length is < 8 or > 4096 || token.Any(ch=> ch is < '!' or > '~'))
            throw new ArgumentException("访问令牌格式有误");
        client = new(handler) {
            BaseAddress = Desktop, Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = 4*1024*1024
        };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",token);
        client.DefaultRequestHeaders.Accept.Add(new("application/json"));
    }
    private static string Read(JsonElement item,string name) =>
        item.TryGetProperty(name,out var value) && value.ValueKind==JsonValueKind.String ? value.GetString()??"" : "";
    private static string Display(string value, string fallback)
    {
        string safe=Regex.Replace(value,@"[\p{Cc}\p{Cf}]"," ").Trim();
        return safe.Length==0?fallback:safe[..Math.Min(96,safe.Length)];
    }
    internal static string Messages(string id)
    {
        if (id.Length is 0 or >1024 || id is "." or ".." || id.Any(c=>char.IsControl(c) || "/\\%?#".Contains(c)))
            throw new ArgumentException("无效的会话标识");
        return "v1/chats/" + Uri.EscapeDataString(id) + "/messages";
    }
    private async Task<JsonDocument> Call(HttpMethod method, string url, string? message, CancellationToken stop)
    {
        using var call = new HttpRequestMessage(method,url);
        if (message!=null) call.Content = new StringContent(JsonSerializer.Serialize(new {text=message}), Encoding.UTF8,"application/json");
        using var result = await client.SendAsync(call,HttpCompletionOption.ResponseContentRead,stop);
        result.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await result.Content.ReadAsByteArrayAsync(stop));
    }
    internal async Task<IReadOnlyList<Chat>> ChatsAsync(CancellationToken stop)
    {
        using var doc=await Call(HttpMethod.Get,"v1/chats?limit=50",null,stop);
        var chats=new List<Chat>();
        foreach (var item in doc.RootElement.GetProperty("items").EnumerateArray().Take(50)) {
            if (item.ValueKind!=JsonValueKind.Object) continue;
            string id=Read(item,"id");
            try { _=Messages(id); } catch(ArgumentException) {continue;}
            chats.Add(new(id,Display(Read(item,"title"),"未命名会话"),Display(Read(item,"network"),"其他平台"),
                Read(item,"type")!="single",item.TryGetProperty("merge",out var m) && m.ValueKind!=JsonValueKind.Null ||
                Read(item,"mergedIntoChatID").Length!=0));
        }
        return chats;
    }
    internal async Task<IReadOnlyList<Line>> LinesAsync(Chat chat,CancellationToken stop)
    {
        using var doc=await Call(HttpMethod.Get,Messages(chat.Id)+"?limit=30",null,stop);
        return doc.RootElement.GetProperty("items").EnumerateArray()
            .Where(m=>m.ValueKind==JsonValueKind.Object).Take(30).Select(m=>{
                bool mine=m.TryGetProperty("isSender",out var v) && v.ValueKind==JsonValueKind.True;
                string text=Read(m,"text");
                return new Line(mine?"我":Display(Read(m,"senderName"),"对方"),
                    string.IsNullOrEmpty(text)?"［非文本消息］":text[..Math.Min(4000,text.Length)],
                    Read(m,"timestamp"),mine);
            }).OrderBy(m=>m.Time,StringComparer.Ordinal).ToList();
    }
    internal async Task SendAsync(Chat chat,string message,CancellationToken stop)
    {
        if (chat.Merged || string.IsNullOrWhiteSpace(message) || message.Length>2000) throw new InvalidOperationException();
        using var doc=await Call(HttpMethod.Post,Messages(chat.Id),message,stop);
        if (string.IsNullOrWhiteSpace(Read(doc.RootElement,"pendingMessageID"))) throw new InvalidDataException();
        // This acknowledges submission only. No automatic retries or inferred read/delivery status.
    }
    public void Dispose() => client.Dispose();
}
