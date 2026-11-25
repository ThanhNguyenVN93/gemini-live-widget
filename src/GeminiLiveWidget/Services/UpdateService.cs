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
    public const string DefaultRepoOwner = "kiemt";
    public const string DefaultRepoName = "gemini-live-widget";
    public const string AllowedAssetPrefix =
        $"https://github.com/{DefaultRepoOwner}/{DefaultRepoName}/releases/download/";

    private const long MaxExtractBytes = 150L * 1024 * 1024;
    private readonly string _allowedPrefix;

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

            if (!url.StartsWith(_allowedPrefix, StringComparison.OrdinalIgnoreCase))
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
        File.Copy(stagedExePath, currentExePath, overwrite: true);

        Process.Start(new ProcessStartInfo
        {
            FileName = currentExePath,
            UseShellExecute = true
        });
    }

    public async Task<ReleaseInfo?> CheckLatestAsync(Version currentVersion, CancellationToken token = default)
    {
        using var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("GeminiLiveWidget/1.0");
        var apiUrl = $"https://api.github.com/repos/{DefaultRepoOwner}/{DefaultRepoName}/releases/latest";
        var json = await http.GetStringAsync(apiUrl, token).ConfigureAwait(false);
        var release = ParseRelease(json);
        if (release is null || !IsNewer(release.Version, currentVersion))
        {
            return null;
        }

        return release;
    }
}
