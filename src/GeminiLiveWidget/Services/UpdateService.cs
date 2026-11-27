using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace GeminiLiveWidget.Services;

/// <summary>
/// GitHub Releases auto-update service following the SKILL.md .NET Windows template.
/// </summary>
public sealed class UpdateService
{
    public const string DefaultRepoOwner = "ThanhNguyenVN93";
    public const string DefaultRepoName = "gemini-live-widget";
    public const string AllowedAssetPrefix =
        $"https://github.com/{DefaultRepoOwner}/{DefaultRepoName}/releases/download/";

    private const long MaxExtractBytes = 150L * 1024 * 1024;
    private static readonly HttpClient SharedHttp = CreateHttpClient();
    private readonly string _allowedPrefix;

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("GeminiLiveWidget/1.1");
        return client;
    }

    public UpdateService(string? testAllowedPrefixOverride = null)
    {
        if (!string.IsNullOrWhiteSpace(testAllowedPrefixOverride) &&
            (testAllowedPrefixOverride.StartsWith("http://127.0.0.1", StringComparison.OrdinalIgnoreCase) ||
             testAllowedPrefixOverride.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase)))
        {
            _allowedPrefix = testAllowedPrefixOverride;
        }
        else
        {
            _allowedPrefix = AllowedAssetPrefix;
        }
    }

    public sealed record ReleaseInfo(Version Version, string ZipUrl, string Sha256Url, string ZipFileName);

    // StartsWith trên chuỗi thô có thể bị vượt qua bằng dot-segment (".../download/../../../evil/...")
    // vì HttpClient tự chuẩn hoá Uri trước khi gửi request, nên chuỗi "trông hợp lệ" lúc kiểm tra
    // không còn là URL thật sự được gọi. Parse thành Uri tuyệt đối rồi so AbsoluteUri đã chuẩn hoá.
    private bool IsAllowedAssetUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttps &&
            !(uri.Scheme == Uri.UriSchemeHttp && (uri.Host == "127.0.0.1" || uri.Host == "localhost")))
        {
            return false; // chỉ https, trừ override test trỏ loopback.
        }
        return uri.AbsoluteUri.StartsWith(_allowedPrefix, StringComparison.OrdinalIgnoreCase);
    }

    public static Version? ParseVersion(string? tagOrVersion)
    {
        if (string.IsNullOrWhiteSpace(tagOrVersion))
        {
            return null;
        }

        var cleaned = tagOrVersion.Trim();
        if (cleaned.StartsWith("v", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[1..];
        }

        var dashIdx = cleaned.IndexOf('-');
        if (dashIdx >= 0)
        {
            cleaned = cleaned[..dashIdx];
        }

        return Version.TryParse(cleaned, out var ver) ? ver : null;
    }

    public static bool IsNewer(Version candidate, Version current) => candidate > current;

    public ReleaseInfo? ParseRelease(string releaseJson)
    {
        using var doc = JsonDocument.Parse(releaseJson);
        var root = doc.RootElement;

        if (root.TryGetProperty("draft", out var draftProp) && draftProp.GetBoolean())
        {
            return null;
        }

        if (root.TryGetProperty("prerelease", out var preProp) && preProp.GetBoolean())
        {
            return null;
        }

        var tagName = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() : null;
        var version = ParseVersion(tagName);
        if (version is null)
        {
            return null;
        }

        if (!root.TryGetProperty("assets", out var assetsProp) || assetsProp.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        string? zipUrl = null;
        string? zipName = null;
        string? shaUrl = null;
        var expectedZipName = $"GeminiLiveWidget-v{version}-win-x64.zip";

        foreach (var asset in assetsProp.EnumerateArray())
        {
            var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
            var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
            {
                continue;
            }

            if (!IsAllowedAssetUrl(url))
            {
                continue;
            }

            if (name.Equals(expectedZipName, StringComparison.OrdinalIgnoreCase))
            {
                zipUrl = url;
                zipName = name;
            }
            else if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
            {
                shaUrl = url;
            }
        }

        if (zipUrl is null || shaUrl is null || zipName is null)
        {
            return null;
        }

        return new ReleaseInfo(version, zipUrl, shaUrl, zipName);
    }

    public static string? ParseSha256(string shaSumsContent, string fileName)
    {
        var lines = shaSumsContent.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var line in lines)
        {
            var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                var hash = parts[0].Trim();
                var target = parts[1].Trim().TrimStart('*');
                if (target.Equals(fileName, StringComparison.OrdinalIgnoreCase) && hash.Length == 64)
                {
                    return hash.ToLowerInvariant();
                }
            }
        }
        return null;
    }

    public static bool VerifySha256(string filePath, string expectedHexHash)
    {
        using var stream = File.OpenRead(filePath);
        var hash = SHA256.HashData(stream);
        var actualHex = Convert.ToHexString(hash).ToLowerInvariant();
        return actualHex.Equals(expectedHexHash.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static string ExtractExe(string zipPath, string destinationDir, string exeName = "GeminiLiveWidget.exe")
    {
        Directory.CreateDirectory(destinationDir);
        var fullDestRoot = Path.GetFullPath(destinationDir);
        if (!fullDestRoot.EndsWith(Path.DirectorySeparatorChar))
        {
            fullDestRoot += Path.DirectorySeparatorChar;
        }

        long totalBytes = 0;
        string? extractedExePath = null;

        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
            {
                continue;
            }

            var targetPath = Path.GetFullPath(Path.Combine(destinationDir, entry.FullName));
            if (!targetPath.StartsWith(fullDestRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Blocked zip path-traversal entry: {entry.FullName}");
            }

            totalBytes += entry.Length;
            if (totalBytes > MaxExtractBytes)
            {
                throw new InvalidDataException("Update archive exceeds maximum allowed size.");
            }

            var parent = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            entry.ExtractToFile(targetPath, overwrite: true);
            if (entry.Name.Equals(exeName, StringComparison.OrdinalIgnoreCase))
            {
                extractedExePath = targetPath;
            }
        }

        return extractedExePath ?? throw new FileNotFoundException($"Executable {exeName} not found in archive.");
    }

    public static void ApplyStagedUpdate(string stagedExePath, string currentExePath)
    {
        var backupPath = currentExePath + ".old";
        if (File.Exists(backupPath))
        {
            File.Delete(backupPath);
        }

        File.Move(currentExePath, backupPath);
        try
        {
            File.Copy(stagedExePath, currentExePath, overwrite: true);
        }
        catch
        {
            // Copy hỏng (AV khóa file staged, đầy ổ, hoặc bị ngắt giữa chừng để lại file 0 byte/cắt
            // cụt) → luôn ghi đè khôi phục từ backup, không chỉ khi currentExePath "chưa tồn tại".
            try { if (File.Exists(backupPath)) File.Move(backupPath, currentExePath, overwrite: true); } catch { }
            throw;
        }

        // Truyền PID hiện tại để instance mới CHỜ process cũ thoát (nhả mutex single-instance)
        // rồi mới lấy mutex — nếu không, instance mới thấy mutex đang bị giữ và tự thoát ngay,
        // kết cục là không bản nào chạy sau update.
        var psi = new ProcessStartInfo
        {
            FileName = currentExePath,
            UseShellExecute = true
        };
        psi.ArgumentList.Add("--updated-from");
        psi.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using var _ = Process.Start(psi);
    }

    public async Task<ReleaseInfo?> CheckLatestAsync(Version currentVersion, CancellationToken token = default)
    {
        var apiUrl = $"https://api.github.com/repos/{DefaultRepoOwner}/{DefaultRepoName}/releases/latest";
        var json = await SharedHttp.GetStringAsync(apiUrl, token).ConfigureAwait(false);
        var release = ParseRelease(json);
        if (release is null || !IsNewer(release.Version, currentVersion))
        {
            return null;
        }

        return release;
    }

    /// <summary>
    /// Downloads the release zip and SHA256SUMS.txt, verifies the SHA-256 checksum, extracts the new executable,
    /// and replaces the current executable in-place before launching the updated version.
    /// </summary>
    public async Task<bool> DownloadAndApplyAsync(ReleaseInfo release, CancellationToken token = default)
    {
        if (!IsAllowedAssetUrl(release.ZipUrl) || !IsAllowedAssetUrl(release.Sha256Url))
        {
            throw new InvalidOperationException("Blocked update download from untrusted URL.");
        }

        var currentExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(currentExe) || !File.Exists(currentExe))
        {
            throw new InvalidOperationException("Cannot determine current executable path.");
        }

        var stageDir = Path.Combine(Path.GetTempPath(), $"glw-update-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stageDir);
        try
        {
            var shaContent = await SharedHttp.GetStringAsync(release.Sha256Url, token).ConfigureAwait(false);
            var expectedHash = ParseSha256(shaContent, release.ZipFileName)
                ?? throw new InvalidDataException($"SHA-256 entry for {release.ZipFileName} not found in SHA256SUMS.txt.");

            // Harden the staging path: ZipFileName reaches this sink from a caller-supplied
            // ReleaseInfo, so strip any directory component before combining it with stageDir.
            var safeZipName = Path.GetFileName(release.ZipFileName);
            if (string.IsNullOrWhiteSpace(safeZipName) || safeZipName is "." or "..")
            {
                throw new InvalidDataException($"Invalid release asset file name: {release.ZipFileName}");
            }

            var zipPath = Path.Combine(stageDir, safeZipName);
            using (var resp = await SharedHttp.GetAsync(release.ZipUrl, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();

                // HttpClient.Timeout chỉ áp dụng tới lúc nhận header với ResponseHeadersRead — phần
                // đọc body có thể treo vô hạn nếu mạng đứt giữa chừng. Thêm timeout riêng + giới hạn
                // dung lượng cho chính lượt tải (ổ đĩa/bộ nhớ không bị tràn bởi response giả mạo lớn).
                using var downloadCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                downloadCts.CancelAfter(TimeSpan.FromMinutes(5));

                await using var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None);
                await using var respStream = await resp.Content.ReadAsStreamAsync(downloadCts.Token).ConfigureAwait(false);
                var buffer = new byte[81920];
                long totalRead = 0;
                int read;
                try
                {
                    while ((read = await respStream.ReadAsync(buffer, downloadCts.Token).ConfigureAwait(false)) > 0)
                    {
                        totalRead += read;
                        if (totalRead > MaxExtractBytes)
                        {
                            throw new InvalidDataException($"Update package exceeds {MaxExtractBytes} bytes — aborting download.");
                        }
                        await fs.WriteAsync(buffer.AsMemory(0, read), downloadCts.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    throw new TimeoutException("Update download timed out after 5 minutes.");
                }
            }

            if (!VerifySha256(zipPath, expectedHash))
            {
                throw new CryptographicException("SHA-256 checksum verification failed for update package.");
            }

            var extractDir = Path.Combine(stageDir, "extracted");
            var stagedExe = ExtractExe(zipPath, extractDir, Path.GetFileName(currentExe));
            ApplyStagedUpdate(stagedExe, currentExe);
            return true;
        }
        finally
        {
            try { Directory.Delete(stageDir, recursive: true); } catch { }
        }
    }
}
