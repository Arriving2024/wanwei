using System.Runtime.InteropServices;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using System.Runtime.InteropServices.WindowsRuntime;
using WinRT;

namespace Wanwei;

/// <summary>Only the item selected by the operator, or a generated calibration chart. No disk or microphone.</summary>
internal sealed class CastSource : IDisposable
{
    [DllImport("d3d11.dll",ExactSpelling=true)]
    private static extern int D3D11CreateDevice(IntPtr adapter,int driver,IntPtr software,uint flags,IntPtr levels,
        uint count,uint sdk,out IntPtr device,out int level,out IntPtr context);
    [DllImport("d3d11.dll",ExactSpelling=true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgi,out IntPtr result);
    private static IDirect3DDevice OpenGpu()
    {
        var iid=new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
        IntPtr raw=IntPtr.Zero,context=IntPtr.Zero,dxgi=IntPtr.Zero,winrt=IntPtr.Zero;
        try{
            Marshal.ThrowExceptionForHR(D3D11CreateDevice(IntPtr.Zero,1,IntPtr.Zero,0x20,IntPtr.Zero,0,7,out raw,out _,out context));
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(raw,in iid,out dxgi));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi,out winrt));
            return MarshalInterface<IDirect3DDevice>.FromAbi(winrt);
        }finally{
            foreach(var p in new[]{winrt,dxgi,context,raw})if(p!=IntPtr.Zero)Marshal.Release(p);
        }
    }
    internal static bool HardwareCheck(){
        if(!GraphicsCaptureSession.IsSupported())return false;
        using var gpu=OpenGpu();
        using var pool=Direct3D11CaptureFramePool.CreateFreeThreaded(gpu,DirectXPixelFormat.B8G8R8A8UIntNormalized,2,new SizeInt32{Width=640,Height=360});
        return true;
    }

    private readonly GraphicsCaptureItem? item;
    private readonly IDirect3DDevice? gpu;
    private readonly Direct3D11CaptureFramePool? pool;
    private readonly GraphicsCaptureSession? session;
    private readonly bool png;
    private volatile bool closed;
    private SizeInt32 size;
    private long last;
    private int number;
    private byte[]? background;
    internal bool Closed=>closed;
    internal bool Chart=>item==null;
    internal CastSource(GraphicsCaptureItem? item,bool usePng)
    {
        this.item=item;png=usePng;
        if(item==null){size=new(){Width=1280,Height=720};return;}
        try {
            size=item.Size;
            CheckSize(size);
            gpu=OpenGpu();
            pool=Direct3D11CaptureFramePool.CreateFreeThreaded(gpu,DirectXPixelFormat.B8G8R8A8UIntNormalized,2,size);
            item.Closed+=OnClosed;
            session=pool.CreateCaptureSession(item);
            session.StartCapture();
        }catch{Dispose();throw;}
    }
    private void OnClosed(GraphicsCaptureItem _,object args)=>closed=true;
    private static void CheckSize(SizeInt32 s)
    {
        if(s.Width<1||s.Height<1||s.Width>8192||s.Height>8192||(long)s.Width*s.Height>16_777_216)
            throw new GuestFailure("所选窗口尺寸不可用，请缩小窗口再试。");
    }

    // Generated entirely in RAM. Horizontal motion, high contrast details and color bars
    // provide a repeatable sample without reading any part of the user's display.
    private SoftwareBitmap ChartBitmap()
    {
        int width=size.Width,height=size.Height;
        if(background==null){
            background=new byte[width*height*4];
            uint[] bars=[0xff82edd2,0xff92ceff,0xff5487ec,0xff9985e7,0xffeb99bc,0xfff3cc79];
            var pixels=MemoryMarshal.Cast<byte,uint>(background.AsSpan());
            for(int y=0;y<height;y++)
                for(int x=0;x<width;x++){
                    int dx=x-640,dy=y-333;
                    double dist=Math.Sqrt(dx*dx+dy*dy);
                    uint color=x%64==0||y%64==0?0xff253446:0xff101823;
                    if(dist<245)color=((int)dist%31<2)?0xff71caaf:0xff1c2d38;
                    if(dist<111)color=0xff80eed0;
                    if(dist<68)color=0xff0f1723;
                    if(y>592 && y<662 && x>=64&&x<1216)color=bars[(x-64)/192];
                    if(y>54&&y<88&&x>=64&&x<1216)color=((x/((x-64)/192+2))%2)==0?0xfff4f7ff:0xff0e1620;
                    pixels[y*width+x]=color;
                }
        }
        var bg=MemoryMarshal.Cast<byte,uint>(background.AsSpan());
        int seq=number++,pos=72+seq*23%1136,prev=72+Math.Max(0,seq-1)*23%1136;
        for(int y=125;y<548;y++){
            for(int x=prev-6;x<=prev+6;x++){
                int dx=x-640,dy=y-333;
                double d=Math.Sqrt(dx*dx+dy*dy);
                uint color=x%64==0||y%64==0?0xff253446:0xff101823;
                if(d<245)color=((int)d%31<2)?0xff71caaf:0xff1c2d38;
                if(d<111)color=0xff80eed0;
                if(d<68)color=0xff0f1723;
                bg[y*width+x]=color;
            }
            for(int x=pos-6;x<=pos+6;x++)bg[y*width+x]=0xffffeeaf;
        }
        return SoftwareBitmap.CreateCopyFromBuffer(background.AsBuffer(),BitmapPixelFormat.Bgra8,width,height,BitmapAlphaMode.Ignore);
    }

    private async Task<SoftwareBitmap?> ReadAsync(CancellationToken stop)
    {
        if(item==null)return ChartBitmap();
        if(closed||pool==null||gpu==null)return null;
        using(var frame=pool.TryGetNextFrame()){
            if(frame==null)return null;
            var next=frame.ContentSize;
            if(next.Width==size.Width&&next.Height==size.Height)
                return await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface,BitmapAlphaMode.Ignore).AsTask(stop).ConfigureAwait(false);
            CheckSize(next);
            size=next;
        }
        pool.Recreate(gpu,DirectXPixelFormat.B8G8R8A8UIntNormalized,2,size);
        return null;
    }
    internal async Task<byte[]?> NextAsync(CancellationToken stop)
    {
        long wait=last+(png?100:33)-Environment.TickCount64;
        if(wait>0)await Task.Delay((int)wait,stop).ConfigureAwait(false);
        stop.ThrowIfCancellationRequested();
        if(closed)return null;
        last=Environment.TickCount64;
        using var bitmap=await ReadAsync(stop).ConfigureAwait(false);
        if(bitmap==null)return null;
        using var buffer=new InMemoryRandomAccessStream();
        var encoder=await BitmapEncoder.CreateAsync(png?BitmapEncoder.PngEncoderId:BitmapEncoder.JpegEncoderId,buffer).AsTask(stop).ConfigureAwait(false);
        encoder.SetSoftwareBitmap(bitmap);
        if(!png){
            double scale=Math.Min(1,Math.Min(1280d/bitmap.PixelWidth,720d/bitmap.PixelHeight));
            if(scale<1){
                encoder.BitmapTransform.ScaledWidth=(uint)Math.Max(1,Math.Floor(bitmap.PixelWidth*scale));
                encoder.BitmapTransform.ScaledHeight=(uint)Math.Max(1,Math.Floor(bitmap.PixelHeight*scale));
                encoder.BitmapTransform.InterpolationMode=BitmapInterpolationMode.Linear;
            }
        }
        await encoder.FlushAsync().AsTask(stop).ConfigureAwait(false);
        if(buffer.Size is 0 or >67108864)throw new InvalidDataException();
        buffer.Seek(0);
        var bytes=new byte[checked((int)buffer.Size)];
        using var reader=new DataReader(buffer.GetInputStreamAt(0));
        var n=await reader.LoadAsync((uint)bytes.Length).AsTask(stop).ConfigureAwait(false);
        if(n!=bytes.Length)throw new EndOfStreamException();
        reader.ReadBytes(bytes);
        return bytes;
    }
    public void Dispose()
    {
        closed=true;
        try {if(item!=null)item.Closed-=OnClosed;}catch{}
        try {session?.Dispose();}finally{try{pool?.Dispose();}finally{gpu?.Dispose();}}
        background=null;
    }
}
