using System.Net;
using System.Net.Http;
using System.Security.Cryptography;

namespace NiloofarVPN.Windows.Services;

public static class FfVpnDownloader
{
    public const string EngineVersion = "1.1.2";
    public const string EngineSha256 = "e39153b0015bc7ff7342d0d0431681f6f9b2175febc5eebd5fa251adea6b548c";
    public const string EngineUrl = "https://github.com/FossilizedProgrammer/firefox-vpn-go/releases/download/v1.1.2/ffvpn-windows-amd64.exe";

    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = true,
        AutomaticDecompression = DecompressionMethods.All
    })
    {
        Timeout = TimeSpan.FromMinutes(3)
    };

    public static string InstallDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NiloofarVPN", "engine");

    public static string EnginePath => Path.Combine(InstallDirectory, "ffvpn.exe");

    public static bool VerifySha256(ReadOnlySpan<byte> content, string expectedHex)
    {
        var actual = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
        return CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.ASCII.GetBytes(actual),
            System.Text.Encoding.ASCII.GetBytes(expectedHex.ToLowerInvariant()));
    }

    public static async Task<bool> IsInstalledAndVerifiedAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(EnginePath))
            return false;

        try
        {
            var installedHash = await ComputeFileSha256Async(EnginePath, cancellationToken);
            return string.Equals(installedHash, EngineSha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static async Task<string> EnsureInstalledAsync(
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(InstallDirectory);

        if (File.Exists(EnginePath))
        {
            var existingHash = await ComputeFileSha256Async(EnginePath, cancellationToken);
            if (string.Equals(existingHash, EngineSha256, StringComparison.OrdinalIgnoreCase))
                return EnginePath;

            File.Delete(EnginePath);
        }

        var temporaryPath = Path.Combine(InstallDirectory, $"ffvpn-{Guid.NewGuid():N}.download");
        try
        {
            using var response = await Client.GetAsync(
                EngineUrl,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            response.EnsureSuccessStatusCode();

            var totalBytes = response.Content.Headers.ContentLength;
            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var destination = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var buffer = new byte[81920];
                long received = 0;
                while (true)
                {
                    var count = await source.ReadAsync(buffer, cancellationToken);
                    if (count == 0)
                        break;

                    await destination.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
                    received += count;
                    if (totalBytes is > 0)
                        progress?.Report(Math.Clamp((double)received / totalBytes.Value, 0d, 1d));
                }

                await destination.FlushAsync(cancellationToken);
            }

            var downloadedHash = await ComputeFileSha256Async(temporaryPath, cancellationToken);
            if (!string.Equals(downloadedHash, EngineSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("امضای SHA-256 موتور با مقدار منتشرشده مطابقت ندارد؛ فایل رد شد.");

            File.Move(temporaryPath, EnginePath, overwrite: true);
            progress?.Report(1d);
            return EnginePath;
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private static async Task<string> ComputeFileSha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var digest = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(digest).ToLowerInvariant();
    }
}
