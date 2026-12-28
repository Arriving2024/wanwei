using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Storage.Streams;

namespace Wanwei;

/// <summary>Local hints only. Does not persist advertisements, unrelated SSIDs, Bluetooth addresses or network identities.</summary>
internal static class PocketDiscovery
{
    internal sealed class Candidate(string ssid,int port,string tag)
    {
        public string Ssid {get;}=ssid;
        public int Port {get;}=port;
        public string Tag {get;}=tag;
        public override string ToString()=>"万维    "+Tag;
    }
    // Service Data UUID-128 in BLE byte order. Windows Guid's default mixed byte order is not the wire format.
    private static readonly byte[] Service=new Guid("9566c0b7-fc42-4eb2-bddb-f2c51833f420").ToByteArray(bigEndian:true).Reverse().ToArray();
    internal static bool TryHint(byte[] value,out byte[] hint)
    {
        hint=[];
        if(value.Length!=26||!value.AsSpan(0,16).SequenceEqual(Service)||value[16]!=1||value[17]!=0||
            BinaryPrimitives.ReadUInt16BigEndian(value.AsSpan(18,2))<1024)return false;
        hint=value[16..];
        return true;
    }
    internal static Candidate? Match(byte[] hint,byte[] name)
    {
        if(hint.Length!=10||hint[0]!=1||hint[1]!=0||name.Length is <1 or >32)return null;
        int port=BinaryPrimitives.ReadUInt16BigEndian(hint.AsSpan(2,2));
        if(port<1024)return null;
        byte[] data=new byte[4+name.Length];hint.AsSpan(0,4).CopyTo(data);name.CopyTo(data,4);
        var digest=SHA256.HashData(data);
        if(!digest.AsSpan(0,6).SequenceEqual(hint.AsSpan(4,6)))return null;
        string ssid;
        try{ssid=new UTF8Encoding(false,true).GetString(name);_ = LocalWifiClientPolicy.EncodeSsid(ssid);}
        catch{return null;}
        if(ssid.Any(c=>char.IsControl(c)||char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format))return null;
        return new(ssid,port,Convert.ToHexString(digest.AsSpan(0,2)));
    }

    // Only names of secured, visible infrastructure networks are considered, in memory, for the duration of a scan.
    // https://learn.microsoft.com/windows/win32/api/wlanapi/ns-wlanapi-wlan_available_network
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct Available
    {
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] internal string Profile;
        internal uint NameLength;
        [MarshalAs(UnmanagedType.ByValArray,SizeConst=32)] internal byte[] Name;
        internal uint BssType,BssidCount,Connectable,Reason,PhyCount;
        [MarshalAs(UnmanagedType.ByValArray,SizeConst=8)] internal uint[] Phys;
        internal uint MorePhy,Quality,Secure,Auth,Cipher,Flags,Reserved;
    }
    internal static bool Layout() => Marshal.SizeOf<Available>()==628&&
        Marshal.OffsetOf<Available>(nameof(Available.Name)).ToInt32()==516&&
        Marshal.OffsetOf<Available>(nameof(Available.Secure)).ToInt32()==608;
    [DllImport("wlanapi.dll",ExactSpelling=true)]
    private static extern uint WlanGetAvailableNetworkList(LocalWifiNative.ClientHandle h, ref Guid id,uint flags,IntPtr reserved,out IntPtr list);
    [DllImport("wlanapi.dll",ExactSpelling=true)]
    private static extern uint WlanScan(LocalWifiNative.ClientHandle h,ref Guid id,IntPtr ssid,IntPtr ie,IntPtr reserved);
    [DllImport("wlanapi.dll",ExactSpelling=true)]
    private static extern void WlanFreeMemory(IntPtr list);
    private static List<byte[]> Visible(LocalWifiNative.ClientHandle h, Guid id)
    {
        IntPtr list=IntPtr.Zero;
        try {
            uint result=WlanGetAvailableNetworkList(h,ref id,0,IntPtr.Zero,out list);
            if(result!=0||list==IntPtr.Zero)throw new LocalWifiClientException("DISCOVERY_NETWORKS",result);
            int n=Marshal.ReadInt32(list);
            if(n is <0 or >2048)throw new InvalidDataException();
            List<byte[]> names=[];
            for(int i=0;i<n;i++){
                var entry=Marshal.PtrToStructure<Available>(IntPtr.Add(list,8+Marshal.SizeOf<Available>()*i));
                if(entry.Secure==0||entry.BssType!=1||entry.BssidCount==0||entry.NameLength is <1 or >32)continue;
                names.Add(entry.Name[..(int)entry.NameLength]);
            }
            return names;
        }finally{ if(list!=IntPtr.Zero)WlanFreeMemory(list); }
    }
    internal static async Task<List<Candidate>> FindAsync(CancellationToken cancel)
    {
        if(!Layout())throw new InvalidDataException("WLAN layout");
        using var h=LocalWifiNative.Open();
        var adapters=LocalWifiNative.Interfaces(h);
        LocalWifiClientPolicy.RequireSingleInterface(adapters.Count);
        Guid id=adapters[0].Id;
        cancel.ThrowIfCancellationRequested();
        var watcher=new BluetoothLEAdvertisementWatcher { ScanningMode=BluetoothLEScanningMode.Passive };
        var hints=new ConcurrentDictionary<string,byte[]>();
        void Received(BluetoothLEAdvertisementWatcher _,BluetoothLEAdvertisementReceivedEventArgs args) {
            try {
                if(cancel.IsCancellationRequested||hints.Count>=64)return;
                foreach(var section in args.Advertisement.GetSectionsByType(0x21)){
                    if(section.Data.Length!=26)continue;
                    using var reader=DataReader.FromBuffer(section.Data);
                    var bytes=new byte[26];reader.ReadBytes(bytes);
                    if(TryHint(bytes,out var hint))hints.TryAdd(Convert.ToHexString(hint),hint);
                }
            } catch(Exception){ /* A single truncated or obsolete advertisement is not a connection. */ }
        }
        watcher.Received+=Received;
        try {
            watcher.Start();
            var err=WlanScan(h,ref id,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
            if(err==5)throw new UnauthorizedAccessException();
            await Task.Delay(TimeSpan.FromSeconds(7),cancel).ConfigureAwait(false);
            if(watcher.Status==BluetoothLEAdvertisementWatcherStatus.Aborted)throw new InvalidOperationException("Bluetooth unavailable");
            var names=Visible(h,id);
            var hits=new List<Candidate>();
            foreach(var candidate in hints.Values) foreach(var name in names) {
                var match=Match(candidate,name);
                if(match!=null&&!hits.Any(c=>c.Ssid==match.Ssid&&c.Port==match.Port))hits.Add(match);
            }
            return hits;
        }finally{
            watcher.Received-=Received;
            try{watcher.Stop();}catch{}
        }
    }
}
