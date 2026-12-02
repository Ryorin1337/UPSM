using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using QRCoder;

namespace UPSM.Core.Cloud;

public sealed record TapTapQrSession(
    string DeviceId,
    string DeviceCode,
    string QrCodeUrl,
    int IntervalSeconds,
    int ExpiresInSeconds,
    byte[] QrPngBytes);

public enum QrPollState
{
    Pending,
    Approved,
    Denied,
    Expired,
}

public sealed record QrPollResult(
    QrPollState State,
    string? Message = null,
    JsonObject? TokenData = null);

public sealed record TapTapLoginResult(
    string SessionToken,
    string ObjectId,
    string Username,
    string Nickname,
    string RawUserJson);

public interface ITapTapAuthClient
{
    Task<TapTapQrSession> RequestQrCodeAsync(CancellationToken ct = default);
    Task<QrPollResult> PollQrCodeAsync(TapTapQrSession session, CancellationToken ct = default);
    Task<TapTapLoginResult> CompleteLoginAsync(JsonObject tokenData, CancellationToken ct = default);
}

/// <summary>
/// TapTap device-code OAuth client for Phigros, matching UPSM/core/taptap_login.py.
/// </summary>
public sealed class TapTapAuthClient : ITapTapAuthClient, IDisposable
{
    public const string ClientId = "rAK3FfdieFob2Nn8Am";
    public const string AppKey = "Qr9AEqtuoSVS3zeD6iVbM4ZC0AtkJcQ89tywVyi0";
    public const string CloudServer = "https://rak3ffdi.cloud.tds1.tapapis.cn";
    public const string ChinaWebHost = "https://accounts.tapapis.cn";
    public const string ChinaApiHost = "https://open.tapapis.cn";
    public const string DeviceCodeUrl = ChinaWebHost + "/oauth2/v1/device/code";
    public const string TokenUrl = ChinaWebHost + "/oauth2/v1/token";
    public const string TapSdkVersion = "2.1";

    private static readonly string[] PendingErrors = { "authorization_pending", "authorization_waiting", "slow_down" };
    private static readonly string[] DeniedErrors = { "access_denied" };
    private static readonly string[] ExpiredErrors = { "expired_token", "invalid_grant", "device_token_expired" };

    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public TapTapAuthClient(HttpClient? httpClient = null)
    {
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    }

    public async Task<TapTapQrSession> RequestQrCodeAsync(CancellationToken ct = default)
    {
        string deviceId = Guid.NewGuid().ToString("N");
        var form = new Dictionary<string, string>
        {
            ["client_id"] = ClientId,
            ["response_type"] = "device_code",
            ["scope"] = "public_profile",
            ["version"] = TapSdkVersion,
            ["platform"] = "unity",
            ["info"] = $"{{'device_id': '{deviceId}'}}",
        };

        var root = await SendFormAsync(DeviceCodeUrl, form, ct);
        var data = root["data"]?.AsObject()
            ?? throw new InvalidOperationException($"获取登录二维码失败：{root.ToJsonString()}");

        string deviceCode = data["device_code"]?.GetValue<string>()
            ?? throw new InvalidOperationException("响应缺少 device_code");
        string qrUrl = data["qrcode_url"]?.GetValue<string>()
            ?? data["verification_url"]?.GetValue<string>()
            ?? throw new InvalidOperationException("响应缺少 qrcode_url");
        int interval = data["interval"]?.GetValue<int>() ?? 5;
        int expiresIn = data["expires_in"]?.GetValue<int>() ?? 300;

        byte[] pngBytes = GenerateQrCodePng(qrUrl);
        return new TapTapQrSession(deviceId, deviceCode, qrUrl, interval, expiresIn, pngBytes);
    }

    public async Task<QrPollResult> PollQrCodeAsync(TapTapQrSession session, CancellationToken ct = default)
    {
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "device_token",
            ["client_id"] = ClientId,
            ["secret_type"] = "hmac-sha-1",
            ["code"] = session.DeviceCode,
            ["version"] = "1.0",
            ["platform"] = "unity",
            ["info"] = JsonSerializer.Serialize(new { device_id = session.DeviceId }),
        };

        var root = await SendFormAsync(TokenUrl, form, ct);
        var data = root["data"] as JsonObject ?? new JsonObject();

        bool success = root["success"]?.GetValue<bool>() ?? false;
        if (success && !data.ContainsKey("error") && data.ContainsKey("mac_key"))
        {
            return new QrPollResult(QrPollState.Approved, null, data);
        }

        string err = (
            data["error"]?.GetValue<string>()
            ?? root["error"]?.GetValue<string>()
            ?? data["error_description"]?.GetValue<string>()
            ?? root["error_description"]?.GetValue<string>()
            ?? string.Empty).ToLowerInvariant();

        if (DeniedErrors.Any(e => err.Contains(e, StringComparison.Ordinal)))
            return new QrPollResult(QrPollState.Denied, "你在 TapTap 中拒绝了本次登录请求。");
        if (ExpiredErrors.Any(e => err.Contains(e, StringComparison.Ordinal)))
            return new QrPollResult(QrPollState.Expired, "二维码已过期，请重新获取。");
        if (PendingErrors.Any(e => err.Contains(e, StringComparison.Ordinal)) || string.IsNullOrEmpty(err))
            return new QrPollResult(QrPollState.Pending);

        string msg = data["error_description"]?.GetValue<string>()
            ?? root["error_description"]?.GetValue<string>()
            ?? err;
        return new QrPollResult(QrPollState.Pending, msg);
    }

    public async Task<TapTapLoginResult> CompleteLoginAsync(JsonObject tokenData, CancellationToken ct = default)
    {
        string scope = tokenData["scope"]?.GetValue<string>() ?? string.Empty;
        string endpoint = scope.Contains("public_profile", StringComparison.Ordinal) ? "profile" : "basic-info";
        string profileUrl = $"{ChinaApiHost}/account/{endpoint}/v1?client_id={ClientId}";

        using var profileReq = new HttpRequestMessage(HttpMethod.Get, profileUrl);
        AddLcSignHeader(profileReq, addAppKey: false);
        profileReq.Headers.TryAddWithoutValidation("Authorization", BuildMacAuthorization(tokenData, "GET", profileUrl));

        using var profileResp = await _http.SendAsync(profileReq, ct);
        string profileBody = await profileResp.Content.ReadAsStringAsync(ct);
        var profileRoot = JsonNode.Parse(profileBody)?.AsObject()
            ?? throw new InvalidOperationException($"获取 TapTap 用户资料失败：{profileBody}");
        var profileData = profileRoot["data"]?.AsObject()
            ?? throw new InvalidOperationException($"获取 TapTap 用户资料失败：{profileBody}");

        var authData = new JsonObject();
        foreach (var kv in profileData)
            authData[kv.Key] = kv.Value?.DeepClone();
        foreach (var kv in tokenData)
            authData[kv.Key] = kv.Value?.DeepClone();

        var bodyObj = new JsonObject
        {
            ["authData"] = new JsonObject { ["taptap"] = authData }
        };

        using var exchangeReq = new HttpRequestMessage(HttpMethod.Post, $"{CloudServer}/1.1/users");
        exchangeReq.Headers.TryAddWithoutValidation("X-LC-Id", ClientId);
        AddLcSignHeader(exchangeReq, addAppKey: true);
        exchangeReq.Content = new StringContent(bodyObj.ToJsonString(), Encoding.UTF8, "application/json");

        using var exchangeResp = await _http.SendAsync(exchangeReq, ct);
        string exchangeBody = await exchangeResp.Content.ReadAsStringAsync(ct);
        var userObj = JsonNode.Parse(exchangeBody)?.AsObject()
            ?? throw new InvalidOperationException($"换取 sessionToken 失败：{exchangeBody}");

        string? sessionToken = userObj["sessionToken"]?.GetValue<string>();
        if (string.IsNullOrEmpty(sessionToken))
            throw new InvalidOperationException($"换取 sessionToken 失败：{exchangeBody}");

        string objectId = userObj["objectId"]?.GetValue<string>() ?? string.Empty;
        string username = userObj["username"]?.GetValue<string>() ?? string.Empty;
        string nickname = userObj["nickname"]?.GetValue<string>() ?? username;

        return new TapTapLoginResult(sessionToken, objectId, username, nickname, exchangeBody);
    }

    public static byte[] GenerateQrCodePng(string url)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
        using var png = new PngByteQRCode(data);
        return png.GetGraphic(10);
    }

    private async Task<JsonObject> SendFormAsync(string url, Dictionary<string, string> form, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        AddLcSignHeader(req, addAppKey: false);
        req.Content = new FormUrlEncodedContent(form);

        using var resp = await _http.SendAsync(req, ct);
        string raw = await resp.Content.ReadAsStringAsync(ct);
        try
        {
            return JsonNode.Parse(raw)?.AsObject()
                ?? throw new InvalidOperationException($"TapTap API 返回空对象 [{(int)resp.StatusCode}]");
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"TapTap API 错误 [{(int)resp.StatusCode}]：{raw}", ex);
        }
    }

    private static void AddLcSignHeader(HttpRequestMessage req, bool addAppKey)
    {
        long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string payload = addAppKey ? $"{ts}{AppKey}" : ts.ToString();
        string digest = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
        req.Headers.TryAddWithoutValidation("X-LC-Sign", $"{digest},{ts}");
    }

    private static string BuildMacAuthorization(JsonObject token, string method, string url)
    {
        var uri = new Uri(url);
        string host = uri.Host;
        int port = uri.Port > 0 ? uri.Port : (uri.Scheme == "https" ? 443 : 80);
        string pathAndQuery = uri.PathAndQuery;

        long ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string nonce = Random.Shared.Next(0, int.MaxValue).ToString();
        string normalized = $"{ts}\n{nonce}\n{method}\n{pathAndQuery}\n{host}\n{port}\n\n";

        string alg = token["mac_algorithm"]?.GetValue<string>() ?? "hmac-sha-1";
        string macKey = token["mac_key"]?.GetValue<string>()
            ?? throw new InvalidOperationException("Token 缺少 mac_key");
        string kid = token["kid"]?.GetValue<string>()
            ?? throw new InvalidOperationException("Token 缺少 kid");

        byte[] keyBytes = Encoding.UTF8.GetBytes(macKey);
        byte[] msgBytes = Encoding.UTF8.GetBytes(normalized);
        byte[] hash = alg switch
        {
            "hmac-sha-256" => HMACSHA256.HashData(keyBytes, msgBytes),
            "hmac-sha-1" => HMACSHA1.HashData(keyBytes, msgBytes),
            _ => throw new NotSupportedException($"不支持的 MAC 算法：{alg}"),
        };

        string sig = Convert.ToBase64String(hash);
        return $"MAC id=\"{kid}\",ts=\"{ts}\",nonce=\"{nonce}\",mac=\"{sig}\"";
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}
