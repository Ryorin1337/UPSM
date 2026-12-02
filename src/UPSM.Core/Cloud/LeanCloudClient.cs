using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using UPSM.Core.Binary;

namespace UPSM.Core.Cloud;

public sealed record CloudUserProfile(
    string ObjectId,
    string Username,
    string Nickname,
    string RawJson);

public sealed record RemoteGameSave(
    string ObjectId,
    string UserObjectId,
    string? GameFileObjectId,
    string? GameFileUrl,
    string UpdatedAt,
    SummaryData ParsedSummary,
    string RawJson);

public sealed record CloudUploadResult(
    string FileObjectId,
    string UpdatedAt,
    string Message);

public interface ILeanCloudClient
{
    Task<CloudUserProfile> GetCurrentUserAsync(string sessionToken, CancellationToken ct = default);
    Task UpdateNicknameAsync(string sessionToken, string userObjectId, string nickname, CancellationToken ct = default);
    Task<IReadOnlyList<RemoteGameSave>> ReadRemoteSavesAsync(string sessionToken, CancellationToken ct = default);
    Task<byte[]> DownloadSaveBytesAsync(string fileUrl, CancellationToken ct = default);
    Task<CloudUploadResult> UploadSaveAsync(string sessionToken, byte[] saveBytes, byte[] summaryBytes, RemoteGameSave targetProfile, CancellationToken ct = default);
}

/// <summary>
/// LeanCloud + Qiniu Cloud storage client for Phigros cloud saves.
/// Implements the exact 5-step upload protocol from UPSM/core/cloud_service.py.
/// </summary>
public sealed class LeanCloudClient : ILeanCloudClient, IDisposable
{
    public const string ServiceBaseUrl = "https://rak3ffdi.cloud.tds1.tapapis.cn/1.1";
    public const string QiniuUploadBaseUrl = "https://upload.qiniup.com/buckets/rAK3Ffdi/objects";
    public const string LcId = "rAK3FfdieFob2Nn8Am";
    public const string LcKey = "Qr9AEqtuoSVS3zeD6iVbM4ZC0AtkJcQ89tywVyi0";
    public const string UserAgent = "LeanCloud-CSharp-SDK/1.0.3";

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public LeanCloudClient(HttpClient? httpClient = null)
    {
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    }

    public async Task<CloudUserProfile> GetCurrentUserAsync(string sessionToken, CancellationToken ct = default)
    {
        string body = await SendLeanCloudAsync(HttpMethod.Get, $"{ServiceBaseUrl}/users/me", sessionToken, null, ct);
        var obj = JsonNode.Parse(body)?.AsObject()
            ?? throw new InvalidOperationException("LeanCloud /users/me 返回空响应");
        string objectId = obj["objectId"]?.GetValue<string>() ?? string.Empty;
        string username = obj["username"]?.GetValue<string>() ?? string.Empty;
        string nickname = obj["nickname"]?.GetValue<string>() ?? username;
        return new CloudUserProfile(objectId, username, nickname, body);
    }

    public async Task UpdateNicknameAsync(string sessionToken, string userObjectId, string nickname, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(userObjectId))
            throw new InvalidOperationException("缺少用户 objectId，无法更新昵称。");

        var payload = new JsonObject { ["nickname"] = nickname };
        await SendLeanCloudAsync(
            HttpMethod.Put,
            $"{ServiceBaseUrl}/users/{userObjectId}",
            sessionToken,
            payload.ToJsonString(),
            ct);
    }

    public async Task<IReadOnlyList<RemoteGameSave>> ReadRemoteSavesAsync(string sessionToken, CancellationToken ct = default)
    {
        var me = await GetCurrentUserAsync(sessionToken, ct);
        string body = await SendLeanCloudAsync(HttpMethod.Get, $"{ServiceBaseUrl}/classes/_GameSave", sessionToken, null, ct);
        var root = JsonNode.Parse(body)?.AsObject()
            ?? throw new InvalidOperationException("LeanCloud /classes/_GameSave 返回空响应");
        var results = root["results"]?.AsArray() ?? new JsonArray();

        var mySaves = new List<RemoteGameSave>();
        var allSaves = new List<RemoteGameSave>();

        foreach (var node in results)
        {
            if (node is not JsonObject obj) continue;
            string objectId = obj["objectId"]?.GetValue<string>() ?? string.Empty;
            string userObjId = (obj["user"] as JsonObject)?["objectId"]?.GetValue<string>()
                ?? (obj["user"]?.GetValue<string>() ?? string.Empty);
            var gameFileObj = obj["gameFile"] as JsonObject;
            string? gfObjId = gameFileObj?["objectId"]?.GetValue<string>();
            string? gfUrl = gameFileObj?["url"]?.GetValue<string>();
            string updatedAt = obj["updatedAt"]?.GetValue<string>() ?? string.Empty;

            var summary = new SummaryData();
            string? summaryB64 = obj["summary"]?.GetValue<string>();
            if (!string.IsNullOrEmpty(summaryB64))
            {
                try
                {
                    summary = PhiStructCodec.ParseSummary(Convert.FromBase64String(summaryB64));
                }
                catch
                {
                    // Keep default summary on parse error
                }
            }

            var item = new RemoteGameSave(objectId, userObjId, gfObjId, gfUrl, updatedAt, summary, obj.ToJsonString());
            allSaves.Add(item);
            if (string.IsNullOrEmpty(me.ObjectId) || string.IsNullOrEmpty(userObjId) || userObjId == me.ObjectId)
                mySaves.Add(item);
        }

        var chosen = mySaves.Count > 0 ? mySaves : allSaves;
        return chosen.OrderByDescending(s => s.UpdatedAt, StringComparer.Ordinal).ToList();
    }

    public async Task<byte[]> DownloadSaveBytesAsync(string fileUrl, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, fileUrl);
        req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        using var resp = await _http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsByteArrayAsync(ct);
    }

    public async Task<CloudUploadResult> UploadSaveAsync(
        string sessionToken,
        byte[] saveBytes,
        byte[] summaryBytes,
        RemoteGameSave targetProfile,
        CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(targetProfile.UserObjectId) || string.IsNullOrEmpty(targetProfile.ObjectId))
            throw new InvalidOperationException("Target profile missing objectId or user.objectId.");

        string userObjId = targetProfile.UserObjectId;
        string saveObjId = targetProfile.ObjectId;
        string? oldFileId = targetProfile.GameFileObjectId;

        // Step 1: POST /fileTokens
        string md5Hex = Convert.ToHexString(MD5.HashData(saveBytes)).ToLowerInvariant();
        var tokenPayload = new JsonObject
        {
            ["name"] = ".save",
            ["__type"] = "File",
            ["ACL"] = new JsonObject { [userObjId] = new JsonObject { ["read"] = true, ["write"] = true } },
            ["prefix"] = "gamesaves",
            ["metaData"] = new JsonObject
            {
                ["size"] = saveBytes.Length,
                ["_checksum"] = md5Hex,
                ["prefix"] = "gamesaves",
            }
        };

        string step1Raw = await SendLeanCloudAsync(
            HttpMethod.Post, $"{ServiceBaseUrl}/fileTokens", sessionToken, tokenPayload.ToJsonString(), ct);
        var tokenInfo = JsonNode.Parse(step1Raw)?.AsObject()
            ?? throw new InvalidOperationException("fileTokens 响应无效");

        string tokenKey = tokenInfo["key"]!.GetValue<string>();
        string upToken = tokenInfo["token"]!.GetValue<string>();
        string newFileObjId = tokenInfo["objectId"]!.GetValue<string>();
        string keyB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(tokenKey));

        // Step 2a: Create Qiniu multipart upload
        string step2aRaw = await SendQiniuAsync(
            HttpMethod.Post, $"{QiniuUploadBaseUrl}/{keyB64}/uploads", upToken, null, null, ct);
        var uploadInfo = JsonNode.Parse(step2aRaw)?.AsObject()
            ?? throw new InvalidOperationException("Qiniu create upload 响应无效");
        string uploadId = uploadInfo["uploadId"]!.GetValue<string>();

        // Step 2b: Upload Part 1
        string step2bRaw = await SendQiniuAsync(
            HttpMethod.Put, $"{QiniuUploadBaseUrl}/{keyB64}/uploads/{uploadId}/1", upToken, saveBytes, "application/octet-stream", ct);
        var partInfo = JsonNode.Parse(step2bRaw)?.AsObject()
            ?? throw new InvalidOperationException("Qiniu upload part 响应无效");
        string etag = partInfo["etag"]!.GetValue<string>();

        // Step 2c: Complete Qiniu upload
        var completePayload = new JsonObject
        {
            ["parts"] = new JsonArray { new JsonObject { ["partNumber"] = 1, ["etag"] = etag } }
        };
        await SendQiniuAsync(
            HttpMethod.Post,
            $"{QiniuUploadBaseUrl}/{keyB64}/uploads/{uploadId}",
            upToken,
            Encoding.UTF8.GetBytes(completePayload.ToJsonString()),
            "application/json",
            ct);

        // Step 3: Callback to LeanCloud
        var callbackPayload = new JsonObject { ["result"] = true, ["token"] = keyB64 };
        await SendLeanCloudAsync(
            HttpMethod.Post, $"{ServiceBaseUrl}/fileCallback", sessionToken, callbackPayload.ToJsonString(), ct);

        // Step 4: Update _GameSave record
        string nowIso = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.000Z");
        var updatePayload = new JsonObject
        {
            ["summary"] = Convert.ToBase64String(summaryBytes),
            ["modifiedAt"] = new JsonObject { ["__type"] = "Date", ["iso"] = nowIso },
            ["gameFile"] = new JsonObject { ["__type"] = "Pointer", ["className"] = "_File", ["objectId"] = newFileObjId },
            ["ACL"] = new JsonObject { [userObjId] = new JsonObject { ["read"] = true, ["write"] = true } },
            ["user"] = new JsonObject { ["__type"] = "Pointer", ["className"] = "_User", ["objectId"] = userObjId },
        };
        await SendLeanCloudAsync(
            HttpMethod.Put, $"{ServiceBaseUrl}/classes/_GameSave/{saveObjId}", sessionToken, updatePayload.ToJsonString(), ct);

        // Step 5: Best-effort delete old file
        if (!string.IsNullOrEmpty(oldFileId))
        {
            try
            {
                await SendLeanCloudAsync(HttpMethod.Delete, $"{ServiceBaseUrl}/files/{oldFileId}", sessionToken, null, ct);
            }
            catch
            {
                // Ignore best-effort cleanup failure
            }
        }

        return new CloudUploadResult(
            newFileObjId,
            nowIso,
            "云存档上传成功！请进入游戏点击【云存档 → 从云端同步】下载生效。");
    }

    private async Task<string> SendLeanCloudAsync(
        HttpMethod method, string url, string sessionToken, string? jsonBody, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, url);
        req.Headers.TryAddWithoutValidation("X-LC-Id", LcId);
        req.Headers.TryAddWithoutValidation("X-LC-Key", LcKey);
        req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        req.Headers.TryAddWithoutValidation("Accept", "application/json");
        req.Headers.TryAddWithoutValidation("X-LC-Session", sessionToken.Trim());
        if (jsonBody is not null)
            req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

        using var resp = await _http.SendAsync(req, ct);
        string body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"LeanCloud API Error [{(int)resp.StatusCode}]: {body}");
        return body;
    }

    private async Task<string> SendQiniuAsync(
        HttpMethod method, string url, string upToken, byte[]? contentBytes, string? contentType, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, url);
        req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        req.Headers.TryAddWithoutValidation("Authorization", $"UpToken {upToken}");
        if (contentBytes is not null)
        {
            var content = new ByteArrayContent(contentBytes);
            if (!string.IsNullOrEmpty(contentType))
                content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
            req.Content = content;
        }

        using var resp = await _http.SendAsync(req, ct);
        string body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"Qiniu API Error [{(int)resp.StatusCode}]: {body}");
        return body;
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}
