using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Wanwei;

/// <summary>One socket endpoint, one peer after pairing, one file after human consent.</summary>
internal sealed class GuestServer : IAsyncDisposable
{
    internal sealed record FileInfoView(string Name,long Bytes,string Hash);
    internal sealed record Decision(string Name,long Bytes,bool Download);
    private readonly FileStream? source;
    private readonly FileInfoView? offer;
    private readonly Func<Decision,CancellationToken,Task<bool>> ask;
    private readonly Func<IPAddress,bool> allowed;
    private readonly IProgress<long>? progress;
    private readonly WebApplication server;
    private readonly CancellationTokenSource lifetime=new();
    private readonly TaskCompletionSource<FileInfoView> done=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object guard=new();
    private IPAddress? peer;
    private bool consumed;
    private int failures;
    private FileStream? received;
    private string authority="";
    internal string Url => $"http://{authority}/";
    internal string Pin {get;}=RandomNumberGenerator.GetInt32(100000000).ToString("D8",System.Globalization.CultureInfo.InvariantCulture);
    internal Task<FileInfoView> Completed=>done.Task;
    private static readonly byte[] Page=MakePage();
    private static byte[] MakePage()
    {
        using var stream=typeof(GuestServer).Assembly.GetManifestResourceStream("Wanwei.PocketPage")!;
        return Encoding.UTF8.GetBytes(new StreamReader(stream,Encoding.UTF8).ReadToEnd().Replace("手机","电脑"));
    }
    internal static string DecodeName(string token)
    {
        if(!Regex.IsMatch(token,@"\A[A-Za-z0-9_-]{1,300}\z"))throw new InvalidDataException();
        string b64=token.Replace('-','+').Replace('_','/');
        string name=new UTF8Encoding(false,true).GetString(Convert.FromBase64String(b64.PadRight((b64.Length+3)/4*4,'=')));
        if(!PocketClient.ValidName(name)||PocketClient.EncodeName(name)!=token)throw new InvalidDataException();
        return name;
    }
    private GuestServer(IPAddress address,Func<IPAddress,bool> allowed,FileStream? source,FileInfoView? offer,
        Func<Decision,CancellationToken,Task<bool>> ask,IProgress<long>? progress)
    {
        this.source=source;this.offer=offer;this.ask=ask;this.progress=progress;this.allowed=allowed;
        // Empty builder avoids loading ambient appsettings, URLs or external hosting-startup assemblies.
        var builder=WebApplication.CreateEmptyBuilder(new WebApplicationOptions{
            ApplicationName=typeof(GuestServer).Assembly.GetName().Name,ContentRootPath=AppContext.BaseDirectory,Args=[]});
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrelCore().ConfigureKestrel(k=>{
            k.AddServerHeader=false;
            k.ResponseHeaderEncodingSelector=key=>key.Equals("Content-Disposition",StringComparison.OrdinalIgnoreCase)?Encoding.UTF8:null;
            k.Limits.MaxConcurrentConnections=12;
            k.Limits.MaxRequestBodySize=PocketClient.MaxBytes;
            k.Limits.MaxRequestHeadersTotalSize=16384;
            k.Limits.MaxRequestHeaderCount=64;
            k.Limits.RequestHeadersTimeout=TimeSpan.FromSeconds(8);
            k.Limits.KeepAliveTimeout=TimeSpan.FromSeconds(8);
            k.Listen(address,0,l=>l.Protocols=HttpProtocols.Http1);
        });
        server=builder.Build();
        server.Run(Serve);
    }

    internal static Task<GuestServer> OpenAsync(GuestRadio radio,string? path,
        Func<Decision,CancellationToken,Task<bool>> ask,IProgress<long> progress,CancellationToken stop)
    {
        var link=radio.Network;
        if(link==null || !radio.Valid())throw new GuestFailure("未能确认本次独立无线网络。");
        return CreateAsync(link.Address,peer=>link.Accepts(peer)&&radio.Valid(),path,ask,progress,stop);
    }
    // Confined to loopback, synthetic fixture in a fresh test directory only.
    internal static Task<GuestServer> TestAsync(string? path,Func<Decision,CancellationToken,Task<bool>> ask,CancellationToken stop)
        =>CreateAsync(IPAddress.Loopback,IPAddress.IsLoopback,path,ask,null,stop);

    private static async Task<GuestServer> CreateAsync(IPAddress address,Func<IPAddress,bool> allowed,string? path,
        Func<Decision,CancellationToken,Task<bool>> ask,IProgress<long>? progress,CancellationToken stop)
    {
        FileStream? file=null;
        GuestServer? host=null;
        try {
            FileInfoView? offer=null;
            if(path!=null){
                string name=Path.GetFileName(path);
                if(!PocketClient.ValidName(name))throw new GuestFailure("文件名不适用于跨平台传输，请换一个短文件名。");
                file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.Asynchronous|FileOptions.SequentialScan);
                if(file.Length>PocketClient.MaxBytes)throw new GuestFailure("文件超过协议可表示范围。");
                offer=new(name,file.Length,Convert.ToHexStringLower(await SHA256.HashDataAsync(file,stop).ConfigureAwait(false)));
                file.Position=0;
            }
            host=new(address,allowed,file,offer,ask,progress);
            await host.server.StartAsync(stop).ConfigureAwait(false);
            var urls=host.server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses;
            var url=new Uri(urls.Single());
            if(url.Scheme!="http"||url.Host!=address.ToString()||url.Port<1024)throw new InvalidOperationException();
            host.authority=url.Authority;
            return host;
        }catch{
            if(host!=null)await host.DisposeAsync().ConfigureAwait(false);
            else file?.Dispose();
            throw;
        }
    }
    private int Authorize(string code,IPAddress ip,bool info)
    {
        lock(guard){
            if(consumed)return 410;
            if(failures>=5)return 429;
            if(!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(Pin),Encoding.UTF8.GetBytes(code))){
                if(code.Length>0)failures++;
                return failures>=5?429:403;
            }
            if(peer!=null&&!peer.Equals(ip)||!info&&peer==null)return 403;
            peer=ip;
            if(!info)consumed=true;
            return 200;
        }
    }
    private static async Task Bytes(HttpContext ctx,byte[] data,string mime,CancellationToken token)
    {
        ctx.Response.ContentType=mime;
        ctx.Response.ContentLength=data.Length;
        await ctx.Response.Body.WriteAsync(data,token).ConfigureAwait(false);
    }
    private static Task Text(HttpContext ctx,string text,CancellationToken token)
        => Bytes(ctx,Encoding.UTF8.GetBytes(text),"text/plain; charset=utf-8",token);
    private async Task Serve(HttpContext ctx)
    {
        var req=ctx.Request;
        var res=ctx.Response;
        var ip=ctx.Connection.RemoteIpAddress;
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token,ctx.RequestAborted);
        var stop=linked.Token;
        res.Headers.CacheControl="private, no-store";
        res.Headers.Connection="close";
        res.Headers["Content-Security-Policy"]="default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; connect-src 'self'; frame-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'self'";
        res.Headers["X-Content-Type-Options"]="nosniff";
        res.Headers["Referrer-Policy"]="same-origin";
        if(ip==null||authority.Length==0||!allowed(ip)||req.Host.Value!=authority||
            req.Headers.ContainsKey("Origin") && req.Headers.Origin.ToString()!="http://"+authority ||
            req.Headers["Sec-Fetch-Site"]=="cross-site"){res.StatusCode=403;return;}
        if(req.QueryString.HasValue||req.Headers.ContainsKey("Transfer-Encoding")||req.Headers.ContainsKey("Content-Encoding")||
            req.Headers.ContainsKey("Expect")){res.StatusCode=400;return;}
        if(req.Method=="GET"&&req.Path=="/"&&req.ContentLength.GetValueOrDefault()==0){
            await Bytes(ctx,Page,"text/html; charset=utf-8",stop); return;
        }
        bool save=req.Path=="/v1/save",info=req.Path=="/v1/info",fetch=req.Path=="/v1/fetch"||save,upload=req.Path=="/v1/upload";
        if(req.Method!="POST"||!info&&!fetch&&!upload||!upload&&!save&&req.ContentLength.GetValueOrDefault()!=0 ||
           upload&&(!req.ContentLength.HasValue||offer!=null)||fetch&&offer==null){res.StatusCode=400;return;}
        if(req.ContentLength>PocketClient.MaxBytes){res.StatusCode=413;return;}
        string name="";
        if(upload){
            try{name=DecodeName(req.Headers["X-Wanwei-Name"].ToString());}
            catch(Exception){res.StatusCode=400;return;}
        }
        var supplied=req.Headers["X-Wanwei-Code"].ToString();
        if(save){
            if(req.ContentLength!=13 || req.Headers.Origin.ToString()!="http://"+authority || req.Headers.ContainsKey("X-Wanwei-Code") ||
               req.ContentType?.Split(';')[0]!="application/x-www-form-urlencoded"){res.StatusCode=400;return;}
            var form=new byte[13];
            using var read=CancellationTokenSource.CreateLinkedTokenSource(stop);
            read.CancelAfter(TimeSpan.FromSeconds(7));
            try{await req.Body.ReadExactlyAsync(form,read.Token).ConfigureAwait(false);}
            catch(Exception){ctx.Abort();return;}
            var field=Encoding.ASCII.GetString(form);
            if(!Regex.IsMatch(field,@"\Acode=[0-9]{8}\z")){res.StatusCode=400;return;}
            supplied=field[5..];
        }
        int code=Authorize(supplied,ip,info);
        if(code!=200){res.StatusCode=code;return;}
        if(info){
            await Text(ctx,offer==null?"WW1|upload":$"WW1|fetch|{PocketClient.EncodeName(offer.Name)}|{offer.Bytes}|{offer.Hash}",stop);
            return;
        }
        try {
            var decision=new Decision(offer?.Name??name,offer?.Bytes??req.ContentLength!.Value,fetch);
            if(!fetch){
                try {LargeTransfer.CheckDisk(Path.GetTempPath(),decision.Bytes);}
                catch(GuestFailure e){
                    res.StatusCode=507;await res.CompleteAsync().ConfigureAwait(false);
                    done.TrySetException(e);return;
                }
            }
            using var wait=CancellationTokenSource.CreateLinkedTokenSource(stop);
            wait.CancelAfter(TimeSpan.FromSeconds(45));
            bool yes;
            try{yes=await ask(decision,wait.Token).WaitAsync(wait.Token).ConfigureAwait(false);}
            catch(OperationCanceledException)when(!stop.IsCancellationRequested){yes=false;}
            if(!yes||!allowed(ip)){
                res.StatusCode=403;
                await res.CompleteAsync().ConfigureAwait(false);
                done.TrySetException(new GuestFailure("未同意本次请求，已结束收发。"));
                return;
            }
            stop.ThrowIfCancellationRequested();
            if(fetch){
                res.ContentLength=offer!.Bytes;
                res.ContentType="application/octet-stream";
                res.Headers.ContentDisposition=LargeTransfer.Attachment(offer.Name);
                await CopyAsync(source!,res.Body,offer.Bytes,stop).ConfigureAwait(false);
                await res.CompleteAsync().ConfigureAwait(false);
                done.TrySetResult(offer);
            }else{
                string tmp=Path.Combine(Path.GetTempPath(),"wanwei-"+Guid.NewGuid().ToString("N")+".part");
                received=new FileStream(tmp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,
                    FileOptions.Asynchronous|FileOptions.DeleteOnClose);
                using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await CopyAsync(req.Body,received,decision.Bytes,stop,hash).ConfigureAwait(false);
                await received.FlushAsync(stop).ConfigureAwait(false);
                received.Position=0;
                var receipt=new FileInfoView(name,decision.Bytes,Convert.ToHexStringLower(hash.GetHashAndReset()));
                received.Position=0;
                try {
                    await Text(ctx,$"WW1|received|{receipt.Bytes}|{receipt.Hash}",stop).ConfigureAwait(false);
                    await res.CompleteAsync().ConfigureAwait(false);
                } finally {done.TrySetResult(receipt);}
            }
        } catch(Exception) {
            done.TrySetException(new GuestFailure("收发未完成，连接已中断或可用空间不足。请核对接收设备。"));
            ctx.Abort();
        }
    }
    private async Task CopyAsync(Stream src,Stream dst,long length,CancellationToken stop,IncrementalHash? digest=null)
    {
        byte[] data=new byte[65536];
        long total=0,last=Environment.TickCount64;
        while(total<length){
            int n=await src.ReadAsync(data.AsMemory(0,(int)Math.Min(data.Length,length-total)),stop).ConfigureAwait(false);
            if(n<1)throw new EndOfStreamException();
            digest?.AppendData(data,0,n);
            await dst.WriteAsync(data.AsMemory(0,n),stop).ConfigureAwait(false);
            total+=n;
            if(total==length||Environment.TickCount64-last>=180){last=Environment.TickCount64;progress?.Report(total);}
        }
        await dst.FlushAsync(stop).ConfigureAwait(false);
    }
    internal async Task SaveAsync(string destination,CancellationToken stop)
    {
        if(received==null||!Completed.IsCompletedSuccessfully||File.Exists(destination))throw new InvalidOperationException();
        LargeTransfer.CheckDisk(destination,Completed.Result.Bytes);
        string dir=Path.GetDirectoryName(Path.GetFullPath(destination))!;
        string tmp=Path.Combine(dir,".wanwei-"+Guid.NewGuid().ToString("N")+".part");
        bool own=false;
        try{
            received.Position=0;
            await using(var file=new FileStream(tmp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,FileOptions.Asynchronous)){
                own=true;
                await received.CopyToAsync(file,stop).ConfigureAwait(false);
                await file.FlushAsync(stop).ConfigureAwait(false);
                file.Position=0;
                if(file.Length!=Completed.Result.Bytes||Convert.ToHexStringLower(await SHA256.HashDataAsync(file,stop).ConfigureAwait(false))!=Completed.Result.Hash)
                    throw new InvalidDataException();
            }
            stop.ThrowIfCancellationRequested();
            File.Move(tmp,destination,false);
            own=false;
        }finally{if(own)try{File.Delete(tmp);}catch(IOException){}}
    }
    private bool stopped;
    internal async Task StopAsync()
    {
        if(stopped)return;
        lifetime.Cancel();
        using var cutoff=new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try{await server.StopAsync(cutoff.Token).ConfigureAwait(false);}
        finally{stopped=true;}
    }
    public async ValueTask DisposeAsync()
    {
        try{await StopAsync().ConfigureAwait(false);}
        finally{
            try{await server.DisposeAsync().ConfigureAwait(false);}
            finally{source?.Dispose();received?.Dispose();lifetime.Dispose();}
        }
    }
}
