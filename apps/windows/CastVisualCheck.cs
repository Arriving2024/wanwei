using Windows.Graphics.Capture;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI.Composition;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;

namespace Wanwei;

/// <summary>Off-screen integration check. Capture target is always our own synthetic composition visual.
/// This code never looks up a desktop, user window, monitor, file or network address.</summary>
internal static class CastVisualCheck
{
    internal static async Task Run()
    {
        using var cut=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var queue=DispatcherQueueController.CreateOnDedicatedThread();
        try{
            var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if(!queue.DispatcherQueue.TryEnqueue(async ()=>{
                try{
                    using var compositor=new Compositor();
                    using var visual=compositor.CreateSpriteVisual();
                    visual.Size=new Vector2(720,400);
                    using var fill=compositor.CreateColorBrush(Windows.UI.Color.FromArgb(255,30,196,148));
                    visual.Brush=fill;
                    var target=GraphicsCaptureItem.CreateFromVisual(visual);
                    foreach(bool png in new[]{true,false}){
                        using var source=new CastSource(target,png);
                        int good=0;
                        for(int i=0;i<48 && good<4;i++){
                            byte red=good%2==0?(byte)32:(byte)218;
                            fill.Color=Windows.UI.Color.FromArgb(255,red,196,148);
                            var arr=await source.NextAsync(cut.Token);
                            if(arr==null)continue;
                            using var buffer=new InMemoryRandomAccessStream();
                            await buffer.WriteAsync(arr.AsBuffer()).AsTask(cut.Token);
                            buffer.Seek(0);
                            var decoder=await BitmapDecoder.CreateAsync(buffer).AsTask(cut.Token);
                            if(decoder.PixelWidth!=720||decoder.PixelHeight!=400)throw new InvalidDataException("Size changed");
                            var read=await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Ignore,
                                new BitmapTransform(),ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage).AsTask(cut.Token);
                            var data=read.DetachPixelData();
                            var offset=(720*200+350)*4;
                            int tol=png?0:6;
                            if(Math.Abs(data[offset]-148)<=tol && Math.Abs(data[offset+1]-196)<=tol && Math.Abs(data[offset+2]-red)<=tol)good++;
                        }
                        if(good<4)throw new InvalidOperationException("Did not see four expected color changes");
                        Console.WriteLine("PASS Windows Graphics Capture on our offscreen visual, 720x400, 4 changing pixel checks, "+(png?"PNG":"JPEG"));
                    }
                    done.TrySetResult();
                }catch(Exception e){done.TrySetException(e);}
            }))throw new InvalidOperationException("Composition thread unavailable");
            await done.Task.WaitAsync(cut.Token).ConfigureAwait(false);
        }finally{await queue.ShutdownQueueAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(6)).ConfigureAwait(false);}
    }
}
