using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;

namespace Wanwei;

internal static class LargeFileChecks
{
    // Synthetic, loopback-only. This test never sends a path chosen by a peer.
    internal static async Task Run(int fetchPort,int uploadPort,bool emulator=false)
    {
        long length=emulator?536_870_985L:4_294_967_369L;
        using var cutoff=new CancellationTokenSource(TimeSpan.FromMinutes(14));
        var stop=cutoff.Token;
        var path=new P0Path(IPAddress.Loopback,IPAddress.Loopback,"host-test",()=>true,true);
        var dir=Directory.CreateTempSubdirectory("wanwei-bulk-").FullName;
        var file=Path.Combine(dir,emulator?"loopback-512MiB.bin":"loopback-4GiB.bin");
        try {
            LargeTransfer.CheckDisk(file,length);
            string original;
            var elapsed=Stopwatch.StartNew();
            using(var down=new PocketClient(path,fetchPort,"08154821")){
                var offer=await down.InspectAsync(stop);
                if(offer==null||offer.Bytes!=length||offer.Name!=Path.GetFileName(file))
                    throw new InvalidDataException("Unexpected synthetic offer");
                original=await down.DownloadAsync(file,null,stop);
                if(new FileInfo(file).Length!=length||original!=offer.Sha256)throw new InvalidDataException();
            }
            Console.WriteLine($"PASS Kotlin to Windows, {length} bytes including disk verification, {elapsed.ElapsedMilliseconds} ms, SHA256 {original}");
            Console.Out.Flush();
            elapsed.Restart();
            using(var up=new PocketClient(path,uploadPort,"08154821")){
                if(await up.InspectAsync(stop)!=null || await up.UploadAsync(file,stop)!=original)
                    throw new InvalidDataException("Upload receipt mismatch");
            }
            Console.WriteLine($"PASS Windows to Kotlin, {length} bytes including SHA256 receipt, {elapsed.ElapsedMilliseconds} ms");
        } finally { File.Delete(file);Directory.Delete(dir); }
    }
}
