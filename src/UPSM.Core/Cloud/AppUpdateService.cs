using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UPSM.Core.Cloud;

public sealed record UpdateManifest(
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("tag")] string? Tag,
    [property: JsonPropertyName("publishedAt")] string? PublishedAt,
    [property: JsonPropertyName("releaseUrl")] string? ReleaseUrl,
    [property: JsonPropertyName("downloadUrl")] string? DownloadUrl,
    [property: JsonPropertyName("sha256")] string? Sha256,
    [property: JsonPropertyName("notes")] string? Notes);

public sealed record UpdateCheckResult(
    bool HasUpdate,
    Version CurrentVersion,
    Version RemoteVersion,
    UpdateManifest Manifest);

public sealed record UpdateDownloadProgress(
    long BytesDownloaded,
    long? TotalBytes,
    double Percent,
    string StatusText);

/// <summary>
/// Checks repository update.json for new releases, verifies SHA256, extracts portable payloads,
/// and spawns a detached PowerShell updater script after the app exits.
/// </summary>
public sealed class AppUpdateService
{
    public const string DefaultManifestUrl =
        "https://raw.githubusercontent.com/Ryorin1337/UPSM/main/update.json";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly HttpClient _http;

    public AppUpdateService(HttpClient? httpClient = null)
    {
        if (httpClient is not null)
        {
            _http = httpClient;
        }
        else
        {
            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("UPSM-Updater/2.0");
            _http.DefaultRequestHeaders.CacheControl = new CacheControlHeaderValue { NoCache = true };
        }
    }

    public static Version ParseVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            throw new FormatException("更新清单缺少版本号");

        string cleaned = raw.Trim();
        if (cleaned.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            cleaned = cleaned[1..];

        int plusIdx = cleaned.IndexOfAny(new[] { '-', '+' });
        if (plusIdx >= 0)
            cleaned = cleaned[..plusIdx];

        if (!Version.TryParse(cleaned, out var ver))
            throw new FormatException($"无法解析版本号：{raw}");

        return NormalizeVersion(ver);
    }

    public static Version NormalizeVersion(Version v) =>
        new(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build), 0);

    public static bool IsNewerVersion(string remoteVersion, Version currentVersion)
    {
        var remote = ParseVersion(remoteVersion);
        var current = NormalizeVersion(currentVersion);
        return remote > current;
    }

    public async Task<UpdateCheckResult> CheckForUpdateAsync(
        Version currentVersion,
        string? manifestSourceOverride = null,
        CancellationToken ct = default)
    {
        string source = !string.IsNullOrWhiteSpace(manifestSourceOverride)
            ? manifestSourceOverride.Trim()
            : (Environment.GetEnvironmentVariable("UPSM_UPDATE_URL") ?? DefaultManifestUrl);

        string json;
        if (File.Exists(source))
        {
            json = await File.ReadAllTextAsync(source, ct);
        }
        else if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.IsFile)
        {
            json = await File.ReadAllTextAsync(uri.LocalPath, ct);
        }
        else
        {
            string urlWithCacheBust = source.Contains('?', StringComparison.Ordinal)
                ? $"{source}&t={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}"
                : $"{source}?t={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";

            using var resp = await _http.GetAsync(urlWithCacheBust, ct);
            resp.EnsureSuccessStatusCode();
            json = await resp.Content.ReadAsStringAsync(ct);
        }

        var manifest = JsonSerializer.Deserialize<UpdateManifest>(json, JsonOpts)
            ?? throw new InvalidDataException("更新清单格式无效");

        if (string.IsNullOrWhiteSpace(manifest.Version))
            throw new InvalidDataException("更新清单缺少 version 字段");

        var current = NormalizeVersion(currentVersion);
        var remote = ParseVersion(manifest.Version);
        return new UpdateCheckResult(remote > current, current, remote, manifest);
    }

    public async Task<string> DownloadAndPrepareUpdateAsync(
        UpdateManifest manifest,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(manifest.DownloadUrl))
            throw new InvalidOperationException("该版本未提供自动下载包地址");

        string stagingRoot = Path.Combine(Path.GetTempPath(), "UPSM_Update");
        if (Directory.Exists(stagingRoot))
            Directory.Delete(stagingRoot, recursive: true);
        Directory.CreateDirectory(stagingRoot);

        string safeTag = string.IsNullOrWhiteSpace(manifest.Tag) ? manifest.Version : manifest.Tag;
        foreach (char ch in Path.GetInvalidFileNameChars())
            safeTag = safeTag.Replace(ch, '_');

        string zipPath = Path.Combine(stagingRoot, $"UPSM-{safeTag}.zip");
        string extractDir = Path.Combine(stagingRoot, "extracted");

        progress?.Report(new UpdateDownloadProgress(0, null, 0, "正在连接下载服务器…"));

        if (File.Exists(manifest.DownloadUrl))
        {
            File.Copy(manifest.DownloadUrl, zipPath, overwrite: true);
            long len = new FileInfo(zipPath).Length;
            progress?.Report(new UpdateDownloadProgress(len, len, 85, "已读取更新包，正在校验…"));
        }
        else
        {
            using var dlClient = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            dlClient.DefaultRequestHeaders.UserAgent.ParseAdd("UPSM-Updater/2.0");

            using var resp = await dlClient.GetAsync(manifest.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            long? total = resp.Content.Headers.ContentLength;

            await using (var remoteStream = await resp.Content.ReadAsStreamAsync(ct))
            await using (var fileStream = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long downloaded = 0;
                int read;
                while ((read = await remoteStream.ReadAsync(buffer, ct)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
                    downloaded += read;

                    double pct = total is > 0
                        ? Math.Clamp(downloaded * 85.0 / total.Value, 0, 85)
                        : 0;
                    string status = total is > 0
                        ? $"正在下载更新：{downloaded / (1024.0 * 1024.0):F1} / {total.Value / (1024.0 * 1024.0):F1} MB"
                        : $"正在下载更新：{downloaded / (1024.0 * 1024.0):F1} MB";
                    progress?.Report(new UpdateDownloadProgress(downloaded, total, pct, status));
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(manifest.Sha256))
        {
            progress?.Report(new UpdateDownloadProgress(0, null, 90, "正在校验文件完整性 (SHA256)…"));
            await using var fs = File.OpenRead(zipPath);
            byte[] hashBytes = await SHA256.HashDataAsync(fs, ct);
            string actual = Convert.ToHexString(hashBytes).ToLowerInvariant();
            string expected = manifest.Sha256.Trim().ToLowerInvariant();
            if (!string.Equals(actual, expected, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"更新包校验失败（期望 {expected[..8]}…，实际 {actual[..8]}…）");
            }
        }

        progress?.Report(new UpdateDownloadProgress(0, null, 95, "正在解压更新包…"));
        ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);

        string payloadDir = FindPayloadRoot(extractDir)
            ?? throw new InvalidDataException("更新包中未找到 UPSM.exe");

        progress?.Report(new UpdateDownloadProgress(0, null, 100, "准备就绪，即将重启应用完成更新…"));
        return payloadDir;
    }

    public void LaunchSelfUpdate(string extractedPayloadDir, string targetAppDir, int currentPid)
    {
        if (!File.Exists(Path.Combine(targetAppDir, "UPSM.exe")))
            throw new DirectoryNotFoundException("当前应用目录未找到 UPSM.exe");
        if (!File.Exists(Path.Combine(extractedPayloadDir, "UPSM.exe")))
            throw new FileNotFoundException("更新目录未找到 UPSM.exe");

        string stagingRoot = Path.Combine(Path.GetTempPath(), "UPSM_Update");
        Directory.CreateDirectory(stagingRoot);
        string scriptPath = Path.Combine(stagingRoot, "apply_update.ps1");

        string script = $$"""
            $ErrorActionPreference = 'Stop'
            $targetPid = {{currentPid}}
            $src = '{{EscapePsSingleQuoted(extractedPayloadDir)}}'
            $dst = '{{EscapePsSingleQuoted(targetAppDir)}}'
            $staging = '{{EscapePsSingleQuoted(stagingRoot)}}'

            $deadline = (Get-Date).AddSeconds(30)
            while ((Get-Date) -lt $deadline) {
                $p = Get-Process -Id $targetPid -ErrorAction SilentlyContinue
                if ($null -eq $p) { break }
                Start-Sleep -Milliseconds 250
            }

            Start-Sleep -Milliseconds 300
            Copy-Item -Path (Join-Path $src '*') -Destination $dst -Recurse -Force
            Start-Process -FilePath (Join-Path $dst 'UPSM.exe')

            try { Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue } catch {}
            """;

        File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        Process.Start(psi);
    }

    private static string? FindPayloadRoot(string extractDir)
    {
        if (File.Exists(Path.Combine(extractDir, "UPSM.exe")))
            return extractDir;

        foreach (string sub in Directory.EnumerateDirectories(extractDir))
        {
            if (File.Exists(Path.Combine(sub, "UPSM.exe")))
                return sub;
        }
        return null;
    }

    private static string EscapePsSingleQuoted(string value) => value.Replace("'", "''");
}
