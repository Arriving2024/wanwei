using System.Net;
using System.Net.Http;
using System.Security.Cryptography;

namespace Wanwei;

internal static class GuestChecks
{
    // Deliberate foreground diagnostic. No TCP listener, file picker or credential output.
    internal static async Task<int> CheckRadioAsync()
    {
        var radio=new GuestRadio();
        bool ok=false;
        try {
            using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(22));
            await radio.StartAsync(cts.Token);
            Console.WriteLine("Independent wireless endpoint observed. No listener or file.");
            await Task.Delay(2000,cts.Token);
            ok=radio.Valid();
        }catch(GuestFailure failure){Console.Error.WriteLine(failure.Message);}
        catch(Exception e){Console.Error.WriteLine("Radio probe stopped: "+e.GetType().Name);}
        finally{
            await radio.DisposeAsync();
            Console.WriteLine($"Temporary connection valid={ok} stop confirmed={radio.Stopped}.");
        }
        return ok&&radio.Stopped?0:1;
    }
    private static byte[] Sample()
    {
        byte[] content=new byte[2*1024*1024+73];
        for(int i=0;i<content.Length;i++)content[i]=(byte)(i*73+19);
        return content;
    }
    private const string Name="万维 测试-01.bin";
    internal static async Task Run(Action<string,bool> check)
    {
        var edge=new GuestRadio.Link(Guid.NewGuid().ToString(),IPAddress.Parse("192.168.42.1"),24);
        check("Guest permits same subnet client",edge.Accepts(IPAddress.Parse("192.168.42.80")));
        foreach(var bad in new[]{"127.0.0.1","192.168.42.255","192.168.42.1","192.168.42.0","192.168.43.2","8.8.8.8","::1"})
            check("Guest rejects non-peer",!edge.Accepts(IPAddress.Parse(bad)));
        check("Guest permits only new interface",GuestRadio.Select([edge],new HashSet<string>(),new HashSet<Guid>())==edge);
        check("Guest excludes previous interface",GuestRadio.Select([edge],new HashSet<string>{edge.Id},new HashSet<Guid>())==null);
        check("Guest excludes station",GuestRadio.Select([edge],new HashSet<string>(),new HashSet<Guid>{Guid.Parse(edge.Id)})==null);
        bool refused=false;
        try{GuestRadio.Select([edge,edge with{Id=Guid.NewGuid().ToString()}],new HashSet<string>(),new HashSet<Guid>());}
        catch(GuestFailure){refused=true;}
        check("Ambiguous wireless network refused",refused);
        check("Guest UTF8 name",GuestServer.DecodeName(PocketClient.EncodeName(Name))==Name);
        using var expiry=new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var token=expiry.Token;
        string dir=Directory.CreateTempSubdirectory("ww-host-").FullName;
        string path=Path.Combine(dir,Name),target=Path.Combine(dir,"saved.bin");
        var link=new P0Path(IPAddress.Loopback,IPAddress.Loopback,"self-test",()=>true,true);
        byte[] data=Sample();
        var sha=Convert.ToHexStringLower(SHA256.HashData(data));
        int accepted=0;
        Task<bool> Accept(GuestServer.Decision d,CancellationToken _)
        {
            if(d.Name!=Name||d.Bytes!=data.Length)return Task.FromResult(false);
            accepted++;
            return Task.FromResult(true);
        }
        try{
            await File.WriteAllBytesAsync(path,data,token);
            await using(var download=await GuestServer.TestAsync(path,Accept,token)){
                using var machine=new PocketClient(link,new Uri(download.Url).Port,download.Pin);
                var offer=await machine.InspectAsync(token);
                check("Guest authenticated info",offer?.Sha256==sha&&offer.Name==Name&&accepted==0);
                check("Guest download",await machine.DownloadAsync(target,null,token)==sha&&File.ReadAllBytes(target).SequenceEqual(data));
                check("Single send consent",(await download.Completed.WaitAsync(token)).Hash==sha&&accepted==1);
            }
            await using(var up=await GuestServer.TestAsync(null,Accept,token)){
                using var machine=new PocketClient(link,new Uri(up.Url).Port,up.Pin);
                check("Guest ready for upload",await machine.InspectAsync(token)==null);
                check("Guest upload",await machine.UploadAsync(path,token)==sha&&(await up.Completed.WaitAsync(token)).Hash==sha&&accepted==2);
                bool stopped=false;
                try{await up.SaveAsync(target,token);}catch(InvalidOperationException){stopped=true;}
                check("No overwrites",stopped);
                File.Delete(target);
                await up.StopAsync();
                await up.SaveAsync(target,token);
                check("Save verified after network stops",File.ReadAllBytes(target).SequenceEqual(data));
            }
            await using(var refuse=await GuestServer.TestAsync(path,(_,_)=>Task.FromResult(false),token)){
                using var machine=new PocketClient(link,new Uri(refuse.Url).Port,refuse.Pin);
                await machine.InspectAsync(token);
                File.Delete(target);
                bool no=false;
                try{await machine.DownloadAsync(target,null,token);}catch(HttpRequestException ex){no=ex.StatusCode==HttpStatusCode.Forbidden;}
                try{await refuse.Completed.WaitAsync(token);}catch(GuestFailure){}
                check("Refusal, no destination",no&&!File.Exists(target)&&Directory.EnumerateFiles(dir).Count()==1);
            }
        }finally{
            File.Delete(target);File.Delete(path);Directory.Delete(dir);
        }
    }
    // Loopback-only synthetic server for headless browser tests. No arguments for paths or IPs.
    internal static async Task BrowserAsync()
    {
        using var expiry=new CancellationTokenSource(TimeSpan.FromSeconds(100));
        var stop=expiry.Token;
        var data=Sample();
        string parent=Directory.CreateTempSubdirectory("ww-browser-").FullName;
        string source=Path.Combine(parent,Name),target=Path.Combine(parent,"target.bin");
        string native=Path.Combine(parent,"万维 视频 01.bin");
        try{
            await File.WriteAllBytesAsync(source,data,stop);
            Task<bool> Accept(GuestServer.Decision d,CancellationToken _)=>Task.FromResult(d.Name==Name&&d.Bytes==data.Length);
            await using var down=await GuestServer.TestAsync(source,Accept,stop);
            await using var up=await GuestServer.TestAsync(null,Accept,stop);
            await using var deny=await GuestServer.TestAsync(source,(_,_)=>Task.FromResult(false),stop);
            await using (var bulk=new FileStream(native,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                for(int i=0;i<5;i++)await bulk.WriteAsync(data,stop);
            }
            await using var browserDownload=await GuestServer.TestAsync(native,(d,_)=>Task.FromResult(d.Bytes==5L*data.Length&&d.Name==Path.GetFileName(native)),stop);
            Console.WriteLine($"TEST {down.Url} {down.Pin} {up.Url} {up.Pin} {deny.Url} {deny.Pin} {browserDownload.Url} {browserDownload.Pin}");
            Console.Out.Flush();
            await Task.WhenAll(up.Completed,down.Completed,browserDownload.Completed).WaitAsync(stop);
            await up.SaveAsync(target,stop);
            if(!(await File.ReadAllBytesAsync(target,stop)).SequenceEqual(data))throw new InvalidDataException();
            bool declined=false;
            try{await deny.Completed.WaitAsync(stop);}catch(GuestFailure){declined=true;}
            if(!declined)throw new InvalidDataException();
            Console.WriteLine("SYNTHETIC_BROWSER_OK");
        }finally{File.Delete(target);File.Delete(source);File.Delete(native);Directory.Delete(parent);}
    }
}
