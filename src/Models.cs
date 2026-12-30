using System.IO.Compression;
using System.Security.Cryptography;

namespace ImpTrax.TinyAsr.Net;

public readonly record struct DownloadProgress(long BytesReceived, long TotalBytes);

public static class ModelDownloader
{
    private static readonly HttpClient Client = new();
    private const string BaseUrl = "https://huggingface.co/TelegramMessenger/TinyASR/resolve/0b8ad96c026b90e3d47e20fa2b3d7b0c87a68239/models/";

    public static async Task<string> DownloadAsync(string name, string? directory = null,
        IProgress<DownloadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var pack = ModelCatalog.Get(name);
        directory ??= ModelCache.DirectoryPath;
        Directory.CreateDirectory(directory);
        var path = Path.GetFullPath(Path.Combine(directory, pack.FileName));
        if (File.Exists(path))
        {
            await using var cached = File.OpenRead(path);
            if (cached.Length == pack.Size &&
                Convert.ToHexString(await SHA256.HashDataAsync(cached, cancellationToken))
                    .Equals(pack.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                progress?.Report(new(pack.Size, pack.Size));
                return path;
            }
        }

        using var response = await Client.GetAsync(BaseUrl + pack.FileName,
            HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long count = 0;
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken)) != 0)
                {
                    count += read;
                    if (count > pack.Size) throw new InvalidDataException($"Unexpected size for {pack.FileName}.");
                    hash.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    progress?.Report(new(count, pack.Size));
                }
            }
            if (count != pack.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(pack.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Size or SHA-256 mismatch for {pack.FileName}.");
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
            return path;
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}

internal static class ModelCache
{
    internal static string DirectoryPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ImpTrax", "TinyAsr");

    internal static string Resolve(string path, string? directory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        path = Path.GetFullPath(path);
        if (!File.Exists(path)) throw new FileNotFoundException($"Model file not found: {path}", path);
        if (!path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)) return path;

        using var input = File.OpenRead(path);
        var digest = Convert.ToHexString(SHA256.HashData(input));
        directory ??= DirectoryPath;
        Directory.CreateDirectory(directory);
        var destination = Path.Combine(directory, digest + Path.GetExtension(Path.GetFileNameWithoutExtension(path)));
        if (File.Exists(destination)) return destination;
        input.Position = 0;
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew))
            using (var gzip = new GZipStream(input, CompressionMode.Decompress))
            {
                gzip.CopyTo(output);
                if (output.Length == 0) throw new InvalidDataException($"Empty gzip model: {path}");
            }
            try { File.Move(temporary, destination); }
            catch (IOException) when (File.Exists(destination)) { }
            return destination;
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    internal static byte[] Unpack(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty) throw new ArgumentException("Model data is empty.", nameof(bytes));
        if (!bytes.StartsWith(new byte[] { 0x1f, 0x8b })) return bytes.ToArray();
        using var input = new MemoryStream(bytes.ToArray());
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        gzip.CopyTo(output);
        return output.ToArray();
    }
}
