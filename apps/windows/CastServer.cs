using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Wanwei;

internal sealed class CastServer:IAsyncDisposable
{
    internal sealed record Statistics(int Frames,long Bytes,long ElapsedMs,double Fps,int LastAckMs,int NoUpdate,int SlowFrames);
    private readonly Func<IPAddress,bool> allowed;
    private readonly Func<CancellationToken,Task<bool>> ask;
    private readonly Func<CastSource> begin;
    private readonly IProgress<Statistics>? progress;
    private readonly WebApplication app;
    private readonly CancellationTokenSource end=new();
    private readonly TaskCompletionSource<Statistics> finished=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int pending,failures;
    private string authority="";
    private static readonly byte[] page=GetPage();
    internal string Url=>"http://"+authority+"/";
    internal string Pin {get;}=RandomNumberGenerator.GetInt32(100000000).ToString("D8",System.Globalization.CultureInfo.InvariantCulture);
    internal Task<Statistics> Finished=>finished.Task;

    private static byte[] GetPage(){
        using var stream=typeof(CastServer).Assembly.GetManifestResourceStream("Wanwei.CastPage")!;
        using var mem=new MemoryStream();stream.CopyTo(mem);return mem.ToArray();
    }
    private CastServer(IPAddress ip,Func<IPAddress,bool> allowed,Func<CancellationToken,Task<bool>> consent,
        Func<CastSource> create,IProgress<Statistics>? progress)
    {
        this.allowed=allowed;ask=consent;begin=create;this.progress=progress;
        var b=WebApplication.CreateEmptyBuilder(new WebApplicationOptions{
            ApplicationName=typeof(CastServer).Assembly.GetName().Name,ContentRootPath=AppContext.BaseDirectory,Args=[]});
        b.Logging.ClearProviders();
        b.WebHost.UseKestrelCore().ConfigureKestrel(k=>{
            k.AddServerHeader=false;
            k.Limits.MaxConcurrentConnections=6;
            k.Limits.MaxConcurrentUpgradedConnections=3;
            k.Limits.MaxRequestBodySize=0;
            k.Limits.MaxRequestHeadersTotalSize=16384;
            k.Limits.MaxRequestHeaderCount=64;
            k.Limits.RequestHeadersTimeout=TimeSpan.FromSeconds(8);
            k.Limits.KeepAliveTimeout=TimeSpan.FromSeconds(8);
            k.Listen(ip,0,l=>l.Protocols=HttpProtocols.Http1);
        });
        app=b.Build();
        app.UseWebSockets();
        app.Run(Serve);
    }
    private async Task<CastServer> Start(IPAddress ip,CancellationToken stop)
    {
        try {
            await app.StartAsync(stop).ConfigureAwait(false);
            var sockets=app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses;
            var uri=new Uri(sockets.Single());
            if(uri.Scheme!="http"||uri.Host!=ip.ToString()||uri.Port<1024)throw new InvalidOperationException();
            authority=uri.Authority;
            return this;
        }catch{await DisposeAsync();throw;}
    }
    internal static Task<CastServer> OpenAsync(GuestRadio radio,Func<CancellationToken,Task<bool>> ask,
        Func<CastSource> create,IProgress<Statistics> progress,CancellationToken stop)
    {
        var local=radio.Network;
        if(local==null||!radio.Valid())throw new GuestFailure("无法确认临时无线连接，未开始投屏。");
        return new CastServer(local.Address,ip=>local.Accepts(ip)&&radio.Valid(),ask,create,progress).Start(local.Address,stop);
    }
    // A local rehearsal can only generate a calibration chart. Never accept a capture target here.
    internal static Task<CastServer> ChartAsync(bool png,bool accept,CancellationToken stop,IProgress<Statistics>? report=null)
        =>new CastServer(IPAddress.Loopback,IPAddress.IsLoopback,_=>Task.FromResult(accept),()=>new CastSource(null,png),report)
            .Start(IPAddress.Loopback,stop);

    private static async Task<string> Read(WebSocket socket,int seconds,CancellationToken stop)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        var input=new byte[16];
        var read=await socket.ReceiveAsync(input.AsMemory(),timeout.Token).ConfigureAwait(false);
        if(read.MessageType==WebSocketMessageType.Close)return "stop";
        if(read.MessageType!=WebSocketMessageType.Text||!read.EndOfMessage||read.Count is <1 or >8)return "";
        return Encoding.ASCII.GetString(input,0,read.Count);
    }
    private static async Task Signal(WebSocket socket,string text,CancellationToken stop)
        =>await socket.SendAsync(Encoding.ASCII.GetBytes(text).AsMemory(),WebSocketMessageType.Text,true,stop).ConfigureAwait(false);

    private async Task Serve(HttpContext context)
    {
        var req=context.Request;var res=context.Response;
        var ip=context.Connection.RemoteIpAddress;
        res.Headers.CacheControl="no-store, private";
        res.Headers["Referrer-Policy"]="no-referrer";
        res.Headers["X-Frame-Options"]="DENY";
        res.Headers["X-Content-Type-Options"]="nosniff";
        res.Headers["Content-Security-Policy"]="default-src 'none'; img-src blob:; style-src 'unsafe-inline'; script-src 'unsafe-inline'; connect-src ws://"+authority+"; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
        if(ip==null||authority.Length==0||!allowed(ip)||req.Host.Value!=authority||req.QueryString.HasValue||
           req.Headers["Sec-Fetch-Site"]=="cross-site"||req.Method!="GET"||req.ContentLength.GetValueOrDefault()!=0||
           req.Headers.ContainsKey("Transfer-Encoding")){res.StatusCode=403;return;}
        if(req.Path=="/"){
            res.ContentType="text/html; charset=utf-8";res.ContentLength=page.Length;
            await res.Body.WriteAsync(page,context.RequestAborted);return;
        }
        if(req.Path!="/screen"||!context.WebSockets.IsWebSocketRequest||req.Headers.Origin.ToString()!="http://"+authority){
            res.StatusCode=403;return;
        }
        if(Volatile.Read(ref pending)!=0 || Volatile.Read(ref failures)>=5){res.StatusCode=410;return;}
        using var socket=await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
        using var life=CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted,end.Token);
        var token=life.Token;
        bool owned=false;
        try{
            var code=await Read(socket,10,token).ConfigureAwait(false);
            if(!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(code),Encoding.ASCII.GetBytes(Pin))){
                int attempts=Interlocked.Increment(ref failures);
                await Signal(socket,attempts>=5?"locked":"wrong",token);
                if(attempts>=5 && Interlocked.CompareExchange(ref pending,1,0)==0)
                    finished.TrySetException(new GuestFailure("投屏码错误次数过多，本轮已停止。"));
                return;
            }
            if(Volatile.Read(ref failures)>=5 || Interlocked.CompareExchange(ref pending,1,0)!=0){
                await Signal(socket,"busy",token);return;
            }
            owned=true;
            await Signal(socket,"waiting",token);
            using var prompt=CancellationTokenSource.CreateLinkedTokenSource(token);
            prompt.CancelAfter(TimeSpan.FromSeconds(45));
            bool yes;
            try{yes=await ask(prompt.Token).WaitAsync(prompt.Token).ConfigureAwait(false);}
            catch(OperationCanceledException){yes=false;}
            if(!yes||token.IsCancellationRequested||!allowed(ip)){
                await Signal(socket,"denied",token);
                finished.TrySetException(new GuestFailure("没有同意本次投屏，未发送画面。"));
                return;
            }
            // The receiver must still be present when the sender agrees.
            await Signal(socket,"ready",token);
            if(await Read(socket,7,token)!="start")throw new GuestFailure("对方已离开，未开始采集。");
            token.ThrowIfCancellationRequested();
            using var source=begin();
            var clock=Stopwatch.StartNew();
            long bytes=0,reported=0,validate=0;
            int frames=0,ack=0,skips=0,slow=0;
            Statistics Stats()=>new(frames,bytes,clock.ElapsedMilliseconds,
                frames*1000d/Math.Max(1,clock.ElapsedMilliseconds),ack,skips,slow);
            while(!source.Closed&&socket.State==WebSocketState.Open&&clock.Elapsed<TimeSpan.FromMinutes(30)){
                token.ThrowIfCancellationRequested();
                if(clock.ElapsedMilliseconds>=validate){
                    if(!allowed(ip))throw new GuestFailure("临时网卡发生变化，已停止。");
                    validate=clock.ElapsedMilliseconds+950;
                }
                var at=clock.ElapsedMilliseconds;
                var packet=await source.NextAsync(token).ConfigureAwait(false);
                if(source.Closed)break;
                if(packet==null){
                    skips++;
                    await Signal(socket,"idle",token);
                }else{
                    using var cutoff=CancellationTokenSource.CreateLinkedTokenSource(token);
                    cutoff.CancelAfter(TimeSpan.FromSeconds(10));
                    await socket.SendAsync(packet.AsMemory(),WebSocketMessageType.Binary,true,cutoff.Token).ConfigureAwait(false);
                }
                // Keep at most one unacknowledged frame. No stale video queue or remote input.
                var answer=await Read(socket,12,token).ConfigureAwait(false);
                if(answer=="stop")break;
                if(answer!="drawn")throw new GuestFailure("对方没有确认画面，已停止。");
                if(packet!=null){
                    frames++;bytes+=packet.LongLength;
                    ack=(int)(clock.ElapsedMilliseconds-at);
                    if(ack>100)slow++;
                }
                if(clock.ElapsedMilliseconds-reported>=500){
                    reported=clock.ElapsedMilliseconds;progress?.Report(Stats());
                }
            }
            if(socket.State==WebSocketState.Open)await Signal(socket,"ended",token);
            finished.TrySetResult(Stats());
        }catch(Exception e){
            if(owned)finished.TrySetException(e is GuestFailure?e:new GuestFailure("画面会话已中断。请核对所选窗口和接收端连接。"));
        }finally{
            try{
                if(socket.State is WebSocketState.Open or WebSocketState.CloseReceived){
                    using var shortStop=new CancellationTokenSource(750);
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure,"",shortStop.Token);
                }
            }catch{}
        }
    }
    public async ValueTask DisposeAsync()
    {
        end.Cancel();
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(4));
        try{await app.StopAsync(timeout.Token).ConfigureAwait(false);}
        finally{await app.DisposeAsync().ConfigureAwait(false);end.Dispose();}
    }
}
