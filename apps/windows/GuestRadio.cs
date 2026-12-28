using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using Windows.Devices.WiFiDirect;
using Windows.Security.Credentials;

namespace Wanwei;

// Windows is the group owner. Only the separate, newly active non-station
// interface may serve a guest. A failure never falls back to Ethernet or home WLAN.
internal sealed class GuestRadio : IAsyncDisposable
{
    internal sealed record Link(string Id,IPAddress Address,int Prefix)
    {
        internal bool Accepts(IPAddress candidate)
        {
            if(candidate.AddressFamily!=AddressFamily.InterNetwork || Prefix is < 16 or > 30 ||
               candidate.Equals(Address) || !Private(Address))return false;
            static uint Number(IPAddress ip) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes());
            uint mask=uint.MaxValue<<(32-Prefix),value=Number(candidate);
            return (Number(Address)&mask)==(value&mask) && (value&~mask)!=0 && (value&~mask)!=~mask;
        }
        public override string ToString()=>"Temporary Wi-Fi Direct link";
    }
    internal static bool Private(IPAddress address)
    {
        byte[] a=address.GetAddressBytes();
        return a.Length==4 && (a[0]==10||a[0]==192&&a[1]==168||a[0]==172&&a[1] is >=16 and <=31);
    }
    internal static void CheckPower()
    {
        using var h=LocalWifiNative.Open();
        var wifi=LocalWifiNative.Interfaces(h);
        if(wifi.Count==0)throw new GuestFailure("没有可用的无线网卡。请检查 Wi-Fi 驱动。");
        if(wifi.All(i=>LocalWifiNative.RadioOn(h,i.Id)==false))
            throw new GuestFailure("电脑 Wi-Fi 开关已关闭。请在系统设置中开启，再重新开始。");
    }
    internal static Link? Select(IEnumerable<Link> active,ISet<string> baseline,ISet<Guid> stations)
    {
        var found=active.Where(a=>!baseline.Contains(a.Id)&&Guid.TryParse(a.Id,out var id)&&!stations.Contains(id)).ToList();
        if(found.Count>1)throw new GuestFailure("发现多条新无线连接。为了避免共享到其他网络，已停止。");
        return found.SingleOrDefault() is {Prefix:>=16 and <=30} single && Private(single.Address)?single:null;
    }
    private static HashSet<Guid> StationIds()
    {
        using var h=LocalWifiNative.Open();
        return LocalWifiNative.Interfaces(h).Select(x=>x.Id).ToHashSet();
    }
    private static NetworkInterface[] Up() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n=>n.OperationalStatus==OperationalStatus.Up).ToArray();
    private static IEnumerable<Link> Candidates()
    {
        foreach(var n in Up())
        {
            if(n.NetworkInterfaceType!=NetworkInterfaceType.Wireless80211 &&
               !n.Description.Contains("Wi-Fi Direct",StringComparison.OrdinalIgnoreCase))continue;
            var p=n.GetIPProperties();
            if(p.GatewayAddresses.Any(g=>g.Address.AddressFamily==AddressFamily.InterNetwork))continue;
            foreach(var addr in p.UnicastAddresses.Where(a=>a.Address.AddressFamily==AddressFamily.InterNetwork))
                yield return new Link(n.Id,addr.Address,addr.PrefixLength);
        }
    }

    private WiFiDirectAdvertisementPublisher? publisher;
    private WiFiDirectConnectionListener? listener;
    private bool attempted,disposed,held;
    private volatile bool terminal;
    internal string Name {get;private set;}="";
    internal string Password {get;private set;}="";
    internal Link? Network {get;private set;}
    internal bool Stopped {get;private set;}=true;

    private void Changed(WiFiDirectAdvertisementPublisher _,WiFiDirectAdvertisementPublisherStatusChangedEventArgs args)
    {
        if(args.Status is WiFiDirectAdvertisementPublisherStatus.Aborted or WiFiDirectAdvertisementPublisherStatus.Stopped)
            terminal=true;
    }
    private void RejectDirect(WiFiDirectConnectionListener _,WiFiDirectConnectionRequestedEventArgs args)
    {
        // Legacy guests enter a password via the OS. Never accept native pairing on their behalf.
        try { args.GetConnectionRequest().Dispose(); }catch(Exception) {}
    }
    internal async Task StartAsync(CancellationToken stop)
    {
        if(disposed||held||!WirelessSessionGate.TryEnter())throw new GuestFailure("有其他无线操作，或上次退出未确认。请先检查网络。");
        held=true;
        stop.ThrowIfCancellationRequested();
        CheckPower();
        var baseline=Up().Select(i=>i.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stations=StationIds();
        Name="DIRECT-WW-Wanwei-"+Convert.ToHexString(RandomNumberGenerator.GetBytes(4));
        Password=Convert.ToHexString(RandomNumberGenerator.GetBytes(10));
        publisher=new();
        listener=new();
        listener.ConnectionRequested+=RejectDirect;
        publisher.StatusChanged+=Changed;
        var a=publisher.Advertisement;
        a.IsAutonomousGroupOwnerEnabled=true;
        a.LegacySettings.IsEnabled=true;
        a.LegacySettings.Ssid=Name;
        a.LegacySettings.Passphrase=new PasswordCredential{Password=Password};
        if(!a.LegacySettings.IsEnabled||!a.IsAutonomousGroupOwnerEnabled||
            a.LegacySettings.Ssid!=Name||a.LegacySettings.Passphrase.Password!=Password)
            throw new GuestFailure("系统没有保留临时网络配置。请检查驱动或关闭冲突的移动热点。");
        attempted=true;
        publisher.Start();
        var until=Environment.TickCount64+18000;
        while(Environment.TickCount64<until)
        {
            stop.ThrowIfCancellationRequested();
            if(terminal||publisher.Status==WiFiDirectAdvertisementPublisherStatus.Aborted)
                throw new GuestFailure("系统停止了建网。请检查 Wi-Fi、移动热点占用和 Wi-Fi Direct 支持。");
            if(publisher.Status==WiFiDirectAdvertisementPublisherStatus.Started &&
                Select(Candidates(),baseline,stations) is Link link)
            {
                await Task.Delay(350,stop).ConfigureAwait(false);
                stations.UnionWith(StationIds());
                if(Select(Candidates(),baseline,stations)==link)
                {
                    Network=link;
                    if(Valid())return;
                }
            }
            await Task.Delay(280,stop).ConfigureAwait(false);
        }
        throw new GuestFailure("没有找到独立的临时网卡，未在原网络开放收发。");
    }
    internal bool Valid()
    {
        try {
            return !disposed && !terminal && Network!=null && publisher?.Status==WiFiDirectAdvertisementPublisherStatus.Started &&
                Candidates().Contains(Network);
        }catch(Exception){return false;}
    }
    public async ValueTask DisposeAsync()
    {
        if(disposed)return;
        disposed=true;
        Name=Password="";
        try{
            if(publisher!=null&&attempted){
                Stopped=false;
                if(publisher.Status is not (WiFiDirectAdvertisementPublisherStatus.Aborted or WiFiDirectAdvertisementPublisherStatus.Stopped))
                    publisher.Stop();
                for(int i=0;i<30;i++){
                    if(publisher.Status is WiFiDirectAdvertisementPublisherStatus.Aborted or WiFiDirectAdvertisementPublisherStatus.Stopped){
                        if(Network==null||!Candidates().Contains(Network)){Stopped=true;break;}
                    }
                    await Task.Delay(200).ConfigureAwait(false);
                }
            }
        }catch(Exception){Stopped=false;}
        finally {
            try { if(publisher!=null)publisher.StatusChanged-=Changed; }catch(Exception){Stopped=false;}
            try { if(listener!=null)listener.ConnectionRequested-=RejectDirect; }catch(Exception){Stopped=false;}
            publisher=null;listener=null;Network=null;
            if(held){WirelessSessionGate.Release(Stopped);held=false;}
        }
    }
}
internal sealed class GuestFailure(string message): Exception(message);
