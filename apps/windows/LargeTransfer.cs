using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;

namespace Wanwei;

internal static class LargeTransfer
{
    // Protocol count must round trip through a JavaScript File.size and Content-Length.
    internal const long MaxBytes = 9007199254740991L;
    internal const long Reserve = 64L * 1024 * 1024;
    internal const int IdleSeconds = 120;
    internal static bool Fits(long bytes,long available) =>
        bytes is >=0 and <=MaxBytes && available>=Reserve && bytes<=available-Reserve;
    internal static void CheckDisk(string path,long bytes)
    {
        var root=Path.GetPathRoot(Path.GetFullPath(path));
        if(string.IsNullOrEmpty(root))throw new IOException();
        if(root.StartsWith(@"\\",StringComparison.Ordinal))
            throw new GuestFailure("请选择本机磁盘。临时直连期间网络共享可能不可用。");
        var drive=new DriveInfo(root);
        if(!drive.IsReady || !Fits(bytes,drive.AvailableFreeSpace))
            throw new GuestFailure("本机可用空间不足，需要文件大小再加 64 MiB 余量。");
        if(bytes>=4294967296L && drive.DriveFormat.Equals("FAT32",StringComparison.OrdinalIgnoreCase))
            throw new GuestFailure("FAT32 放不下这份文件。请另选支持大文件的磁盘。");
    }
    internal static string Size(long n)=> n<1024?$"{n} B":n<1048576?$"{n/1024d:F1} KiB":
        n<1073741824L?$"{n/1048576d:F2} MiB":$"{n/1073741824d:F2} GiB";
    internal static string Rate(long n,long started){
        var ms=Environment.TickCount64-started;
        return ms<200 || n<1_048_576?"":$"   ·   {n/1048576d*1000/ms:F1} MiB/s";
    }
    internal static string Attachment(string name)
    {
        if(!PocketClient.ValidName(name))throw new InvalidDataException();
        return "attachment; filename=\""+name.Replace('%','_')+"\"; filename*=UTF-8''"+Uri.EscapeDataString(name);
    }

    // One bounded read at a time, no preliminary pass over a multi-GiB source.
    internal sealed class Upload(FileStream file,IProgress<long>? progress) : HttpContent
    {
        internal string? Digest {get;private set;}
        protected override bool TryComputeLength(out long length) {length=file.Length;return true;}
        protected override Task SerializeToStreamAsync(Stream output,TransportContext? context)
            => SerializeToStreamAsync(output,context,CancellationToken.None);
        protected override async Task SerializeToStreamAsync(Stream output,TransportContext? context,CancellationToken stop)
        {
            if(file.Position!=0||Digest!=null)throw new InvalidOperationException();
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer=new byte[128*1024];
            long total=0, last=Environment.TickCount64;
            long length=file.Length;
            while(total<length){
                int n=await file.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,length-total)),stop).ConfigureAwait(false);
                if(n==0)throw new EndOfStreamException();
                hash.AppendData(buffer,0,n);
                await output.WriteAsync(buffer.AsMemory(0,n),stop).ConfigureAwait(false);
                total+=n;
                if(total==length || Environment.TickCount64-last>=180){
                    progress?.Report(total);last=Environment.TickCount64;
                }
            }
            if(file.Length!=total)throw new InvalidDataException();
            Digest=Convert.ToHexStringLower(hash.GetHashAndReset());
        }
    }
}
