using System.IO.Compression;
using System.Runtime.Loader;
using System.Security.Cryptography;
using Sdcb.SimdPaddleOCR.ModelProvider;

namespace Screenshot.Ocr;

/// <summary>Only the pinned provider DLL is extracted and loaded, never arbitrary NuGet content.</summary>
internal sealed record OcrModelPackage(string Tier, int DownloadMiB, long DllBytes, string Sha256)
{
    public const string Version = "1.0.0";
    private const long MaxPackageBytes = 110 * 1024 * 1024;
    private string PackageId => $"Sdcb.SimdPaddleOCR.Models.ChineseV6{Tier}";
    private string FileName => PackageId + ".dll";

    public string CachePath(string dataDirectory) =>
        Path.Combine(dataDirectory, "ocr-models", Tier.ToLowerInvariant(), Version, FileName);

    // Keep the verified handle open through LoadFromStream. The host loads plugins in a
    // collectible context and must not hold a file lock after loading.
    public FileStream? OpenVerified(string path)
    {
        if (!File.Exists(path)) return null;
        var file = File.OpenRead(path);
        try
        {
            if (file.Length == DllBytes && Convert.ToHexString(SHA256.HashData(file)) == Sha256)
            {
                file.Position = 0;
                return file;
            }
        }
        catch
        {
            file.Dispose();
            throw;
        }
        file.Dispose();
        return null;
    }

    public PaddleOcrModelBundle Load(FileStream verifiedFile)
    {
        var context = AssemblyLoadContext.GetLoadContext(typeof(OcrModelPackage).Assembly)!;
        var assembly = context.Assemblies.FirstOrDefault(a => a.GetName().Name == PackageId)
            ?? context.LoadFromStream(verifiedFile);
        var type = assembly.GetType($"{PackageId}.ChineseV6{Tier}Models", throwOnError: true)!;
        return (PaddleOcrModelBundle)type.GetProperty("Default")!.GetValue(null)!;
    }

    public async Task InstallAsync(HttpClient client, string path, IProgress<int>? progress, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N");
        var archive = temp + ".nupkg";
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            await DownloadAsync(client, archive, progress, timeout.Token).ConfigureAwait(false);

            using (var zip = ZipFile.OpenRead(archive))
            {
                var entry = zip.GetEntry($"lib/netstandard2.0/{FileName}");
                if (entry?.Length != DllBytes) throw new InvalidDataException(FileName);
                await using var input = entry.Open();
                await using var output = File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await input.CopyToAsync(output, token).ConfigureAwait(false);
            }

            using (var file = OpenVerified(temp))
                if (file is null) throw new InvalidDataException(FileName);
            token.ThrowIfCancellationRequested();
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(archive);
            File.Delete(temp);
        }
    }

    private async Task DownloadAsync(HttpClient client, string archive, IProgress<int>? progress, CancellationToken token)
    {
        var id = PackageId.ToLowerInvariant();
        var url = $"https://api.nuget.org/v3-flatcontainer/{id}/{Version}/{id}.{Version}.nupkg";
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        long? size = response.Content.Headers.ContentLength;
        if (size > MaxPackageBytes) throw new InvalidDataException(PackageId);
        await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using var output = File.Open(archive, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var buffer = new byte[81920];
        long received = 0;
        int last = -1;
        int count;
        long total = size is > 0 ? size.Value : DownloadMiB * 1024L * 1024;
        while ((count = await source.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            received += count;
            if (received > MaxPackageBytes) throw new InvalidDataException(PackageId);
            await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            int percent = (int)Math.Min(99, received * 100 / total);
            if (percent == last) continue;
            last = percent;
            progress?.Report(percent);
        }
        progress?.Report(100);
    }
}
