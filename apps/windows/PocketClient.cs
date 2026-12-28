using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Wanwei;

/// <summary>HTTP over the chosen local-only Wi-Fi link. No proxy, DNS, redirects or automatic retry.</summary>
internal sealed class PocketClient : IDisposable
{
    internal const long MaxBytes = LargeTransfer.MaxBytes;
    internal sealed record Offer(string Name, long Bytes, string Sha256);
    private readonly HttpClient http;
    private readonly P0Path path;
    private readonly string code;
    private bool inspected, claimed;
    private Offer? offer;

    internal PocketClient(P0Path path, int port, string code)
    {
        if (port is < 1024 or > 65535 || !Regex.IsMatch(code, "^[0-9]{8}\\z") ||
            !(path.IsLocalHotspot || path.LoopbackHostTest) || !path.Verify())
            throw new InvalidOperationException("连接参数或临时网卡不可用");
        this.path = path; this.code = code;
        var handler = new SocketsHttpHandler {
            UseProxy = false, UseCookies = false, AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(8),
            MaxResponseHeadersLength = 16,
            ConnectCallback = async (context, stop) => {
                if (context.DnsEndPoint.Host != path.Remote.ToString() || context.DnsEndPoint.Port != port || !path.Verify())
                    throw new IOException("连接路径变化");
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                try {
                    socket.Bind(new IPEndPoint(path.Local, 0));
                    await socket.ConnectAsync(new IPEndPoint(path.Remote, port), stop);
                    if (!path.Verify() || socket.LocalEndPoint is not IPEndPoint local || !local.Address.Equals(path.Local))
                        throw new IOException("网络已变化");
                    return new NetworkStream(socket, ownsSocket: true);
                } catch { socket.Dispose(); throw; }
            }
        };
        http = new(handler) {
            BaseAddress = new Uri($"http://{path.Remote}:{port}/"), Timeout = Timeout.InfiniteTimeSpan
        };
    }

    private HttpRequestMessage Request(string op)
    {
        if (!path.Verify()) throw new IOException("临时连接已变化");
        var message = new HttpRequestMessage(HttpMethod.Post, "v1/" + op) { Version = HttpVersion.Version11 };
        message.Headers.Add("X-Wanwei-Code", code);
        message.Headers.ExpectContinue = false;
        message.Headers.ConnectionClose = true;
        return message;
    }
    private static async Task<string> ReadSmall(HttpResponseMessage response, CancellationToken stop)
    {
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is not (>= 1 and <= 1024)) throw new InvalidDataException();
        await response.Content.LoadIntoBufferAsync(1024, stop);
        return await response.Content.ReadAsStringAsync(stop);
    }

    internal static bool ValidName(string name)
    {
        if (name.Length is 0 or > 200 || Encoding.UTF8.GetByteCount(name)>200 || name!=name.Trim() ||
            name.EndsWith('.') || name.IndexOfAny(Path.GetInvalidFileNameChars())>=0 ||
            Regex.IsMatch(name, @"[\p{C}]") ||
            Regex.IsMatch(name, @"^(?:CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])\s*(?:\.|$)", RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
            return false;
        return true;
    }
    internal static string EncodeName(string name)
    {
        if (!ValidName(name)) throw new InvalidDataException("文件名不适用");
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(name)).TrimEnd('=').Replace('+','-').Replace('/','_');
    }
    internal static Offer? ParseInfo(string raw)
    {
        if (raw == "WW1|upload") return null;
        var fields = raw.Split('|');
        if (fields.Length != 5 || fields[0] != "WW1" || fields[1] != "fetch" ||
            !Regex.IsMatch(fields[2], @"\A[A-Za-z0-9_-]{1,300}\z") ||
            !Regex.IsMatch(fields[3], @"\A[0-9]{1,16}\z") ||
            !long.TryParse(fields[3], out long length) || length is < 0 or > MaxBytes ||
            !Regex.IsMatch(fields[4], @"\A[0-9a-f]{64}\z")) throw new InvalidDataException();
        var base64 = fields[2].Replace('-','+').Replace('_','/');
        var name = new UTF8Encoding(false,true).GetString(Convert.FromBase64String(base64.PadRight((base64.Length + 3) / 4 * 4, '=')));
        if (!ValidName(name) || EncodeName(name)!=fields[2]) throw new InvalidDataException();
        return new Offer(name,length,fields[4]);
    }

    internal async Task<Offer?> InspectAsync(CancellationToken stop)
    {
        using var call = Request("info");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        using var result = await http.SendAsync(call,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        offer = ParseInfo(await ReadSmall(result,timeout.Token));
        inspected = true;
        return offer;
    }

    internal async Task<string> UploadAsync(string source, CancellationToken stop,IProgress<long>? progress=null)
    {
        if (!inspected || claimed || offer != null) throw new InvalidOperationException();
        await using var file = new FileStream(source, FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.Asynchronous|FileOptions.SequentialScan);
        long size = file.Length;
        if (size > MaxBytes) throw new InvalidDataException();
        string name=EncodeName(Path.GetFileName(source));
        using var call=Request("upload");
        var body=new LargeTransfer.Upload(file,progress);
        call.Content=body;
        call.Content.Headers.ContentLength=size;
        call.Headers.Add("X-Wanwei-Name",name);
        claimed=true;
        using var result=await http.SendAsync(call,HttpCompletionOption.ResponseHeadersRead,stop);
        result.EnsureSuccessStatusCode();
        var digest=body.Digest??throw new InvalidDataException("上传未完成");
        if (await ReadSmall(result,stop) != $"WW1|received|{size}|{digest}")
            throw new InvalidDataException("文件回执与本机摘要不一致");
        return digest;
    }

    internal async Task<string> DownloadAsync(string destination, IProgress<long>? progress, CancellationToken stop)
    {
        if (!inspected || claimed || offer == null || File.Exists(destination) || Directory.Exists(destination))
            throw new InvalidOperationException();
        LargeTransfer.CheckDisk(destination,offer.Bytes);
        var dir=Path.GetDirectoryName(Path.GetFullPath(destination))!;
        string temp=Path.Combine(dir, ".wanwei-" + Guid.NewGuid().ToString("N") + ".part");
        bool own=false;
        try {
            await using (var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous)) {
                own=true;
                using var call=Request("fetch");
                claimed=true;
                using var result=await http.SendAsync(call,HttpCompletionOption.ResponseHeadersRead,stop);
                result.EnsureSuccessStatusCode();
                if (result.Content.Headers.ContentLength != offer.Bytes) throw new InvalidDataException();
                await using var input=await result.Content.ReadAsStreamAsync(stop);
                byte[] block=new byte[65536];
                long total=0,last=Environment.TickCount64;
                while (total<offer.Bytes) {
                    int count=await input.ReadAsync(block.AsMemory(0,(int)Math.Min(block.Length,offer.Bytes-total)),stop);
                    if (count==0) throw new EndOfStreamException();
                    await file.WriteAsync(block.AsMemory(0,count),stop);
                    total+=count;
                    if (total==offer.Bytes || Environment.TickCount64-last>=180) {
                        last=Environment.TickCount64; progress?.Report(total);
                    }
                }
                await file.FlushAsync(stop);
            }
            await using (var verify=File.OpenRead(temp)) {
                string digest=Convert.ToHexStringLower(await SHA256.HashDataAsync(verify,stop));
                if (verify.Length!=offer.Bytes || digest!=offer.Sha256) throw new InvalidDataException();
            }
            stop.ThrowIfCancellationRequested();
            File.Move(temp,destination,overwrite:false);
            own=false;
            return offer.Sha256;
        } finally { if (own) try { File.Delete(temp); } catch (IOException) {} }
    }

    public void Dispose() => http.Dispose();
}
