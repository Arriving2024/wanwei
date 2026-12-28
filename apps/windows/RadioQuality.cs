using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Wanwei;

/// <summary>Read-only WLAN quality snapshots. No profile, network name, MAC address or scan.</summary>
internal static class RadioQuality
{
    // wlanapi.h: 6 32-bit fields followed by variable-length link array.
    // WLAN_RATE_SET contains a ULONG and 126 USHORTs. No native pointers in this response.
    internal const int Header=24,Stride=16+4+126*2;
    internal sealed record Link(int Id,uint Mhz,int Rssi);
    internal sealed record Snapshot(bool Mlo,Link[] Links)
    {
        public string Status => (Mlo ? "系统报告 MLO" : "系统未报告 MLO") + "   ·   " + Links.Length+" 条链路";
        public string Bands => string.Join("    /    ",Links.Select(l=>l.Mhz==0?"频率未知":l.Mhz+" MHz"));
    }

    [DllImport("wlanapi.dll",ExactSpelling=true)]
    private static extern uint WlanQueryInterface(LocalWifiNative.ClientHandle handle,ref Guid id,uint op,IntPtr reserved,out uint size,out IntPtr ptr,out uint valueType);
    [DllImport("wlanapi.dll",ExactSpelling=true)]
    private static extern void WlanFreeMemory(IntPtr ptr);

    internal static Snapshot? Parse(ReadOnlySpan<byte> input)
    {
        if(input.Length<Header)return null;
        int count=BinaryPrimitives.ReadInt32LittleEndian(input[20..]);
        int mlo=BinaryPrimitives.ReadInt32LittleEndian(input[16..]);
        if(mlo is <0 or >1 || count is <1 or >16 || input.Length<Header+count*Stride)return null;
        var links=new List<Link>(count);
        for(int i=0;i<count;i++){
            var data=input.Slice(Header+i*Stride,Stride);
            uint frequency=BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
            // The SDK names this field Mhz. Microsoft documents kHz. Accept either observed convention.
            if(frequency>=2_000_000)frequency/=1000;
            if(frequency is <2000 or >7200)frequency=0;
            var rssi=BinaryPrimitives.ReadInt32LittleEndian(data[12..]);
            links.Add(new(data[0],frequency,rssi));
        }
        return new(mlo==1,links.ToArray());
    }
    internal static string Read(string? onlyInterface=null)
    {
        try{
            using var h=LocalWifiNative.Open();
            var rows=new List<string>();
            foreach(var station in LocalWifiNative.Interfaces(h)){
                var id=station.Id;
                if(onlyInterface!=null && (!Guid.TryParse(onlyInterface,out Guid target)||target!=id))continue;
                if(station.State!=1){
                    rows.Add(LocalWifiNative.RadioOn(h,id)==false?"无线开关已关闭，暂无链路":"没有活动无线连接");
                    continue;
                }
                IntPtr data=IntPtr.Zero;
                try{
                    const uint realtimeConnectionQuality=19;
                    var result=WlanQueryInterface(h,ref id,realtimeConnectionQuality,IntPtr.Zero,out var size,out data,out _);
                    if(result!=0 || data==IntPtr.Zero || size<Header || size>65536){
                        rows.Add("当前驱动或系统未提供链路数据");continue;
                    }
                    byte[] bytes=new byte[(int)size];
                    Marshal.Copy(data,bytes,0,(int)size);
                    var view=Parse(bytes);
                    rows.Add(view==null?"系统未返回可解析的链路":view.Status+"   ·   "+view.Bands);
                }finally{if(data!=IntPtr.Zero)WlanFreeMemory(data);}
            }
            return rows.Count==0?"无可查询的无线接口":string.Join("\n",rows);
        }catch(Exception){return "未能读取系统反馈，请检查无线服务或驱动。";}
    }
    internal static void Tests(Action<string,bool> check)
    {
        byte[] b=new byte[Header+2*Stride];
        b[16]=1; b[20]=2;
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(Header+4),5180000);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(Header+Stride+4),2412);
        check("MLO two reported links",Parse(b) is {Mlo:true,Links:[{Mhz:5180},{Mhz:2412}]});
        check("MLO missing link data",Parse(b.AsSpan(0,b.Length-1))==null);
        b[16]=0; b[20]=1;
        check("MLO single station",Parse(b) is {Mlo:false,Links.Length:1});
        b[20]=255;
        check("MLO invalid link count",Parse(b)==null);
        check("MLO empty",Parse([])==null);
    }
}

internal sealed class RadioWindow: Window
{
    private readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(2)};
    private readonly TextBlock value=HubUi.Label("正在读取无线连接…",18,HubUi.Accent,true,12);
    private readonly TextBlock update=HubUi.Label("只读采样，不扫描附近设备。",14,HubUi.Muted,false,8);
    private int samples;
    private bool busy;
    internal RadioWindow()
    {
        HubUi.WindowStyle(this,"万维  ·  Wi-Fi 7 实测",805,595);
        var root=new StackPanel{Margin=new(28)};
        root.Children.Add(HubUi.Label("万维     /     无线诊断",15,HubUi.Accent,true));
        root.Children.Add(HubUi.Label("这次连接用了几条链路？",27,null,true,14));
        var monitor=new StackPanel();
        monitor.Children.Add(HubUi.Label("本机已连接的无线网卡",16,HubUi.Blue,true));
        monitor.Children.Add(value);monitor.Children.Add(update);
        root.Children.Add(HubUi.Box(monitor,16));
        root.Children.Add(HubUi.Label("Wi-Fi 7 多链路需要无线网卡、驱动和接入点共同协商。这里每两秒查询一次，只显示系统给出的 MLO 状态和链路频率。",16,HubUi.Muted,false,18));
        root.Children.Add(HubUi.Label("电脑建网时，应在加入临时网络的一端检查。普通路由器的 MLO 状态不能代表直连，多条链路也不能证明数据已按频段叠加。",15,HubUi.Warning,false,13));
        var close=HubUi.Action("返回万维",true,20);
        close.Click+=(_,_)=>Close();
        root.Children.Add(close);
        Content=HubUi.Scroll(root);
        Loaded+=async(_,_)=>{timer.Start();await Refresh();};
        timer.Tick+=async(_,_)=>await Refresh();
        Closed+=(_,_)=>timer.Stop();
    }
    private async Task Refresh()
    {
        if(busy)return;
        busy=true;
        try{
            value.Text=await Task.Run(()=>RadioQuality.Read());
            update.Text=$"第 {++samples} 次读取    ·    未收集无线名称或硬件地址";
        } finally {busy=false;}
    }
}
