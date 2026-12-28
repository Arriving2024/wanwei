using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Wanwei;

internal static class HubSelfTests
{
    private sealed class Mock : HttpMessageHandler
    {
        internal int Count;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken cancel)
        {
            Count++;
            if (r.RequestUri?.GetLeftPart(UriPartial.Authority)!="http://127.0.0.1:23373" ||
                r.Headers.Authorization?.ToString()!="Bearer synthetic-only") throw new InvalidOperationException();
            string f = r.RequestUri.AbsolutePath;
            if (f=="/v1/chats" && r.Method==HttpMethod.Get) return new(HttpStatusCode.OK){
                Content = new StringContent("""{"items":[{"id":"!peer:example","network":"Sample","type":"single","title":"Example"},{"id":"!merged:example","merge":{"chatIDs":[]},"title":"Combined"},{"id":"../reject","title":"Bad"}]}""")
            };
            if (Uri.UnescapeDataString(f)!="/v1/chats/!peer:example/messages")throw new InvalidDataException();
            if (r.Method==HttpMethod.Get) return new(HttpStatusCode.OK){ Content=new StringContent(
                """{"items":[{"timestamp":"2025-01-02","isSender":true,"text":"second"},{"timestamp":"2025-01-01","senderName":"only","text":"first"}]}""")};
            using var data=JsonDocument.Parse(await r.Content!.ReadAsStringAsync(cancel));
            if (r.Method!=HttpMethod.Post || data.RootElement.GetProperty("text").GetString()!="hello / 你好")
                throw new InvalidDataException();
            return new(HttpStatusCode.OK){ Content=new StringContent("""{"pendingMessageID":"mock"}""")};
        }
    }
    internal static void Run(Action<string,bool> check)
    {
        static bool Reject(Action action) { try{action();return false;}catch{return true;} }
        RadioQuality.Tests(check);
        var temp = new LocalWifiNative.Connection { State=1, Mode=1, Ssid="test"u8.ToArray() };
        check("May restore from owned temporary WLAN",LocalWifiClientPolicy.IsOwnedTemporaryConnection(temp,"test"u8));
        check("Keep third party WLAN",!LocalWifiClientPolicy.IsOwnedTemporaryConnection(temp,"other"u8));
        check("Keep unknown WLAN",!LocalWifiClientPolicy.IsOwnedTemporaryConnection(null,"test"u8));
        temp.Mode=0;
        check("Keep user profile on same SSID",!LocalWifiClientPolicy.IsOwnedTemporaryConnection(temp,"test"u8));
        check("WLAN available network API layout",PocketDiscovery.Layout());
        var advert=Convert.FromHexString("20F43318C5F2DBBDB24E42FCB7C066950100c4516849220b8925");
        check("Android BLE service data",PocketDiscovery.TryHint(advert,out var hint));
        check("Adjacent hotspot match",PocketDiscovery.Match(hint,Encoding.UTF8.GetBytes("Wanwei-Test")) is {Port:50257,Tag:"6849",Ssid:"Wanwei-Test"});
        check("Unrelated WLAN ignored",PocketDiscovery.Match(hint,Encoding.UTF8.GetBytes("Unknown"))==null);
        advert[0]^=1;
        check("Unrelated BLE ignored",!PocketDiscovery.TryHint(advert,out _));
        check("Truncated BLE ignored",!PocketDiscovery.TryHint(advert[..15],out _));
        foreach(var bad in new[]{"..","nul","CON.txt","a/b","xx:yy","D:\\temp","x\n","x\u202etxt","zz.",new string('春',68)})
            check("pocket unsafe filename",!PocketClient.ValidName(bad));
        check("pocket UTF8 name",PocketClient.ValidName("万维 文档-01.txt"));
        check("pocket upload mode",PocketClient.ParseInfo("WW1|upload")==null);
        var hash=new string('1',64);
        string name=PocketClient.EncodeName("万维 测试-01.bin");
        check("pocket download metadata",PocketClient.ParseInfo($"WW1|fetch|{name}|0|{hash}")==new PocketClient.Offer("万维 测试-01.bin",0,hash));
        foreach (string raw in new[]{"WW1|upload|bad","WW2|upload","WW1|fetch|%%|0|0",$"WW1|fetch|{name}|9007199254740992|{hash}",
            $"WW1|fetch|{name}|-1|{hash}",$"WW1|fetch|{name}|1|{hash}0",$"WW1|fetch|Li4|1|{hash}"})
            check("pocket invalid metadata",Reject(()=>PocketClient.ParseInfo(raw)));
        check("large file size in offer",PocketClient.ParseInfo($"WW1|fetch|{name}|4294967369|{hash}")?.Bytes==4294967369L);
        check("64 bit file sizes",LargeTransfer.Fits(4294967369L,4294967369L+LargeTransfer.Reserve));
        check("storage margin",!LargeTransfer.Fits(4294967369L,4294967369L+LargeTransfer.Reserve-1));
        check("invalid storage count",!LargeTransfer.Fits(-2,long.MaxValue)&&!LargeTransfer.Fits(long.MaxValue,long.MaxValue));
        check("no guest route downgrade",Reject(()=>new PocketClient(new(IPAddress.Loopback,IPAddress.Loopback,"",()=>true),10240,"00000000")));
        check("pocket pin only ASCII",Reject(()=>new PocketClient(new(IPAddress.Loopback,IPAddress.Loopback,"",()=>true,true),10240,"0000000a")));
        check("Beeper loopback",InboxClient.Desktop.Host=="127.0.0.1"&&InboxClient.Desktop.Port==23373);
        foreach(string id in new[]{"..","/a","b\\c","bad%2f","?abc","#fragment","a\n"})
            check("invalid conversation ID rejected",Reject(()=>InboxClient.Messages(id)));
        check("reject token with line break",Reject(()=>new InboxClient("abc\r\ninvalid")));
        var handler=new Mock();
        using var client=new InboxClient("synthetic-only",handler);
        var chats=client.ChatsAsync(default).GetAwaiter().GetResult();
        check("Beeper mock chat boundaries",chats.Count==2&&chats[0].Network=="Sample"&&!chats[0].Merged&&chats[1].Merged);
        var messages=client.LinesAsync(chats[0],default).GetAwaiter().GetResult();
        check("Beeper mock message order",messages.Count==2&&messages[0].Text=="first"&&messages[1].Mine);
        check("merged chat write denied",Reject(()=>client.SendAsync(chats[1],"blocked",default).GetAwaiter().GetResult()));
        check("empty chat write denied",Reject(()=>client.SendAsync(chats[0]," ",default).GetAwaiter().GetResult()));
        client.SendAsync(chats[0],"hello / 你好",default).GetAwaiter().GetResult();
        check("Beeper mock handler only one submission",handler.Count==3);
        Task.Run(()=>GuestChecks.Run(check)).GetAwaiter().GetResult();
    }

    // Integration test uses test-only Android JVM server on the loopback interface. No real user files.
    internal static async Task VerifyPeerAsync(int fetchPort,int sendPort)
    {
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var path=new P0Path(IPAddress.Loopback,IPAddress.Loopback,"host-test",()=>true,true);
        byte[] data=new byte[2*1024*1024+73];
        for(int i=0;i<data.Length;i++) data[i]=(byte)(i*73+19);
        string expected=Convert.ToHexStringLower(SHA256.HashData(data));
        string dir=Directory.CreateTempSubdirectory("wanwei-loop-").FullName;
        string dest=Path.Combine(dir,"万维 测试-01.bin");
        try {
            using(var download=new PocketClient(path,fetchPort,"08154821")){
                var offer=await download.InspectAsync(cts.Token);
                if(offer==null || offer.Name!=Path.GetFileName(dest)||offer.Bytes!=data.Length||offer.Sha256!=expected)
                    throw new InvalidDataException("Fixture offer mismatch");
                await File.WriteAllBytesAsync(dest,[12,23],cts.Token);
                bool rejected=false;
                try {await download.DownloadAsync(dest,null,cts.Token);}catch(InvalidOperationException){rejected=true;}
                if(!rejected||!(await File.ReadAllBytesAsync(dest,cts.Token)).SequenceEqual(new byte[]{12,23}))throw new InvalidDataException("Destination replaced");
                File.Delete(dest);
                string hash=await download.DownloadAsync(dest,null,cts.Token);
                if(hash!=expected||!(await File.ReadAllBytesAsync(dest,cts.Token)).SequenceEqual(data))
                    throw new InvalidDataException("Fixture receive mismatch");
            }
            using(var upload=new PocketClient(path,sendPort,"08154821")){
                if(await upload.InspectAsync(cts.Token)!=null||await upload.UploadAsync(dest,cts.Token)!=expected)
                    throw new InvalidDataException("Fixture upload mismatch");
            }
            Console.WriteLine($"PASS Android JVM and Windows .NET loopback, both directions, {data.Length} bytes each, SHA-256 {expected}");
        }finally{
            File.Delete(dest);
            Directory.Delete(dir);
        }
    }
}
