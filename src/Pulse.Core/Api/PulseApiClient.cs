using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Pulse.Core.Models;

namespace Pulse.Core.Api;

public sealed record PulseCredentials(string SessionToken, string CsrfToken, string Origin);

/// <summary>
/// Pulse HTTP API client matching pulse-server internal/httpapi and pulse-android's PulseApi.kt.
/// Disables automatic redirects so session cookies are never leaked across origins.
/// </summary>
public sealed class PulseApiClient : IDisposable
{
    public const string SessionCookieName = "pulse_session";
    public const string CsrfCookieName = "pulse_csrf";
    public const string CsrfHeaderName = "X-CSRF-Token";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly Func<string> _baseUrlProvider;
    private readonly Func<PulseCredentials?> _credentialsProvider;
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;

    public PulseApiClient(
        Func<string> baseUrlProvider,
        Func<PulseCredentials?> credentialsProvider,
        HttpClient? httpClient = null)
    {
        _baseUrlProvider = baseUrlProvider;
        _credentialsProvider = credentialsProvider;
        if (httpClient is not null)
        {
            _http = httpClient;
            _ownsHttpClient = false;
        }
        else
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                ConnectTimeout = TimeSpan.FromSeconds(10),
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            };
            _http = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(30),
            };
            _ownsHttpClient = true;
        }
    }

    public static string DeriveCsrfToken(string sessionToken)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes("pulse-csrf:" + sessionToken));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public static string OriginOf(string rawUrl)
    {
        if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri))
        {
            throw new ArgumentException($"地址无效：{rawUrl}", nameof(rawUrl));
        }

        if (uri.Scheme is not ("http" or "https") || string.IsNullOrEmpty(uri.Authority))
        {
            throw new ArgumentException($"地址缺少协议或主机：{rawUrl}", nameof(rawUrl));
        }

        return $"{uri.Scheme}://{uri.Authority}";
    }

    public static string NormalizeBaseUrl(string rawUrl) =>
        rawUrl.Trim().TrimEnd('/');

    public static PulseCredentials CreateCredentials(string baseUrl, string sessionToken) =>
        new(sessionToken.Trim(), DeriveCsrfToken(sessionToken.Trim()), OriginOf(baseUrl));

    public string BuildOidcHandoffUrl()
    {
        var baseUrl = NormalizeBaseUrl(_baseUrlProvider());
        // pulse-server internal/httpapi/oidc.go checks handoff == "android" to trigger pulse://auth/callback?code=...
        return $"{baseUrl}/api/v1/auth/login?handoff=android";
    }

    public string BuildOidcDesktopHandoffUrl(string loopbackCallbackUri)
    {
        var baseUrl = NormalizeBaseUrl(_baseUrlProvider());
        return $"{baseUrl}/api/v1/auth/login?handoff=desktop&callback_uri={Uri.EscapeDataString(loopbackCallbackUri)}";
    }

    public string BuildMessageWebUrl(string messageId)
    {
        var baseUrl = NormalizeBaseUrl(_baseUrlProvider());
        return $"{baseUrl}/messages/{Uri.EscapeDataString(messageId)}";
    }

    public async Task<AuthInfo> GetAuthInfoAsync(CancellationToken ct = default)
    {
        var envelope = await SendAsync<AuthInfoEnvelope>(
            HttpMethod.Get, "/api/v1/auth/info", body: null, requireAuth: false, ct: ct);
        return envelope.Data;
    }

    public async Task<string> ExchangeHandoffAsync(string code, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(new HandoffRequest(code), JsonOptions);
        var envelope = await SendAsync<HandoffEnvelope>(
            HttpMethod.Post, "/api/v1/auth/handoff", body: body, requireAuth: false, ct: ct);
        return envelope.Data.Session;
    }

    public async Task<bool> VerifySessionAsync(string? explicitSessionToken = null, CancellationToken ct = default)
    {
        using var req = CreateRequest(HttpMethod.Get, "/api/v1/session", body: null, requireAuth: false, explicitSessionToken);
        HttpResponseMessage resp;
        try
        {
            resp = await _http.SendAsync(req, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new PulseNetworkException(ex);
        }

        using (resp)
        {
            var status = (int)resp.StatusCode;
            if (status is >= 300 and <= 399)
            {
                throw new PulseHttpException(status, "redirect_blocked", "服务器返回重定向，已阻止");
            }

            if (resp.StatusCode == HttpStatusCode.Unauthorized)
            {
                return false;
            }

            var text = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                throw BuildHttpException(status, text);
            }

            try
            {
                var env = JsonSerializer.Deserialize<SessionEnvelope>(text, JsonOptions)
                          ?? throw new PulseProtocolException("会话校验响应为空");
                return env.Data.Authenticated;
            }
            catch (PulseException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new PulseProtocolException("会话校验响应不是有效 JSON，服务器地址可能不指向 Pulse 服务", ex);
            }
        }
    }

    public async Task<MessagePage> FetchMessagesAsync(
        int limit = 50,
        string? status = null,
        string? channel = null,
        string? query = null,
        string? cursor = null,
        string? tag = null,
        CancellationToken ct = default)
    {
        var parts = new List<string> { $"limit={Math.Clamp(limit, 1, 100)}" };
        if (!string.IsNullOrWhiteSpace(cursor)) parts.Add($"cursor={Uri.EscapeDataString(cursor)}");
        if (!string.IsNullOrWhiteSpace(status) && status != "all") parts.Add($"status={Uri.EscapeDataString(status)}");
        if (!string.IsNullOrWhiteSpace(channel) && channel != "all") parts.Add($"channel={Uri.EscapeDataString(channel)}");
        if (!string.IsNullOrWhiteSpace(tag) && tag != "all") parts.Add($"tag={Uri.EscapeDataString(tag)}");
        if (!string.IsNullOrWhiteSpace(query)) parts.Add($"q={Uri.EscapeDataString(query)}");

        var path = "/api/v1/messages?" + string.Join("&", parts);
        var env = await SendAsync<MessageListEnvelope>(HttpMethod.Get, path, ct: ct);
        return new MessagePage(env.Data ?? new List<PulseMessage>(), env.Meta?.HasMore == true, env.Meta?.NextCursor);
    }

    public async Task<PulseMessage> MarkMessageReadAsync(string messageId, CancellationToken ct = default)
    {
        var body = JsonSerializer.Serialize(new UpdateMessageRequest(Status: "read"), JsonOptions);
        var env = await SendAsync<MessageEnvelope>(
            HttpMethod.Patch, $"/api/v1/messages/{Uri.EscapeDataString(messageId)}", body: body, ct: ct);
        return env.Data;
    }

    public async Task<int> MarkAllReadAsync(string? channel = null, string? tag = null, CancellationToken ct = default)
    {
        var body = string.IsNullOrWhiteSpace(channel) && string.IsNullOrWhiteSpace(tag)
            ? "{}"
            : JsonSerializer.Serialize(new MarkAllReadRequest(Channel: channel, Tag: tag), JsonOptions);
        var env = await SendAsync<MarkAllReadEnvelope>(
            HttpMethod.Post, "/api/v1/messages/mark-all-read", body: body, ct: ct);
        return env.Data.Updated;
    }

    public async Task<IReadOnlyList<TagSummary>> FetchTagsAsync(string? channel = null, CancellationToken ct = default)
    {
        var path = string.IsNullOrWhiteSpace(channel) || channel == "all"
            ? "/api/v1/tags"
            : $"/api/v1/tags?channel={Uri.EscapeDataString(channel)}";
        var env = await SendAsync<TagListEnvelope>(HttpMethod.Get, path, ct: ct);
        return env.Data ?? new List<TagSummary>();
    }

    public async Task<IReadOnlyList<PulseChannel>> FetchChannelsAsync(CancellationToken ct = default)
    {
        var env = await SendAsync<ChannelListEnvelope>(HttpMethod.Get, "/api/v1/channels", ct: ct);
        return env.Data ?? new List<PulseChannel>();
    }

    public async Task<DeviceRecord> RegisterDeviceAsync(
        string installationId,
        string name,
        string platform = "windows",
        string? userAgent = null,
        CancellationToken ct = default)
    {
        try
        {
            return await PostRegisterDeviceAsync(installationId, name, platform, userAgent, ct);
        }
        catch (PulseHttpException ex) when (ex.Status == 422 && string.Equals(platform, "windows", StringComparison.OrdinalIgnoreCase))
        {
            // Graceful fallback for older Pulse servers (< v0.8.6) that do not recognize "windows".
            return await PostRegisterDeviceAsync(installationId, name, "desktop_pwa", userAgent, ct);
        }
    }

    private async Task<DeviceRecord> PostRegisterDeviceAsync(
        string installationId,
        string name,
        string platform,
        string? userAgent,
        CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(
            new RegisterDeviceRequest(installationId, name, platform, userAgent),
            JsonOptions);
        var env = await SendAsync<DeviceEnvelope>(HttpMethod.Post, "/api/v1/devices", body: body, ct: ct);
        return env.Data;
    }

    public async Task<WsTicket> RequestWsTicketAsync(CancellationToken ct = default)
    {
        var env = await SendAsync<WsTicketEnvelope>(HttpMethod.Post, "/api/v1/ws-ticket", body: "{}", ct: ct);
        return env.Data;
    }

    public async Task<IReadOnlyList<PulseEvent>> FetchEventsAsync(long afterSequence, int limit = 100, CancellationToken ct = default)
    {
        var path = $"/api/v1/events?after_sequence={afterSequence}&limit={Math.Clamp(limit, 1, 200)}";
        var env = await SendAsync<EventListEnvelope>(HttpMethod.Get, path, ct: ct);
        return env.Data ?? new List<PulseEvent>();
    }

    public async Task LogoutAsync(CancellationToken ct = default)
    {
        await SendNoContentAsync(HttpMethod.Delete, "/api/v1/session", ct: ct);
    }

    private HttpRequestMessage CreateRequest(
        HttpMethod method,
        string pathAndQuery,
        string? body,
        bool requireAuth,
        string? explicitSessionToken = null)
    {
        var baseUrl = NormalizeBaseUrl(_baseUrlProvider());
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            throw new PulseProtocolException("未配置服务器地址");
        }

        var fullUri = new Uri(baseUrl + pathAndQuery, UriKind.Absolute);
        var req = new HttpRequestMessage(method, fullUri);
        req.Headers.TryAddWithoutValidation("Accept", "application/json");

        var creds = explicitSessionToken is not null
            ? CreateCredentials(baseUrl, explicitSessionToken)
            : _credentialsProvider();

        if (creds is null && requireAuth)
        {
            throw new PulseHttpException(401, "unauthorized", "未登录");
        }

        if (creds is not null)
        {
            req.Headers.TryAddWithoutValidation(
                "Cookie",
                $"{SessionCookieName}={creds.SessionToken}; {CsrfCookieName}={creds.CsrfToken}");

            if (method != HttpMethod.Get)
            {
                req.Headers.TryAddWithoutValidation(CsrfHeaderName, creds.CsrfToken);
                req.Headers.TryAddWithoutValidation("Origin", creds.Origin);
            }
        }

        if (body is not null)
        {
            req.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }
        else if (method == HttpMethod.Post || method == HttpMethod.Patch || method == HttpMethod.Put)
        {
            req.Content = new StringContent("", Encoding.UTF8, "application/json");
        }

        return req;
    }

    private async Task<T> SendAsync<T>(
        HttpMethod method,
        string pathAndQuery,
        string? body = null,
        bool requireAuth = true,
        CancellationToken ct = default)
    {
        using var req = CreateRequest(method, pathAndQuery, body, requireAuth);
        HttpResponseMessage resp;
        try
        {
            resp = await _http.SendAsync(req, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new PulseNetworkException(ex);
        }

        using (resp)
        {
            var status = (int)resp.StatusCode;
            var text = await resp.Content.ReadAsStringAsync(ct);

            if (status is >= 300 and <= 399)
            {
                throw new PulseHttpException(status, "redirect_blocked", "服务器返回重定向，已阻止");
            }

            if (!resp.IsSuccessStatusCode)
            {
                throw BuildHttpException(status, text);
            }

            try
            {
                return JsonSerializer.Deserialize<T>(text, JsonOptions)
                       ?? throw new PulseProtocolException("服务端响应为空");
            }
            catch (PulseException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new PulseProtocolException("服务端响应无法解析（不是合法的 Pulse JSON 接口）", ex);
            }
        }
    }

    private async Task SendNoContentAsync(
        HttpMethod method,
        string pathAndQuery,
        CancellationToken ct = default)
    {
        using var req = CreateRequest(method, pathAndQuery, body: null, requireAuth: true);
        HttpResponseMessage resp;
        try
        {
            resp = await _http.SendAsync(req, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new PulseNetworkException(ex);
        }

        using (resp)
        {
            var status = (int)resp.StatusCode;
            if (status is >= 300 and <= 399)
            {
                throw new PulseHttpException(status, "redirect_blocked", "服务器返回重定向，已阻止");
            }

            if (!resp.IsSuccessStatusCode)
            {
                var text = await resp.Content.ReadAsStringAsync(ct);
                throw BuildHttpException(status, text);
            }
        }
    }

    private static PulseHttpException BuildHttpException(int status, string body)
    {
        try
        {
            var env = JsonSerializer.Deserialize<ErrorEnvelope>(body, JsonOptions);
            if (env?.Error is not null)
            {
                return new PulseHttpException(status, env.Error.Code, env.Error.Message, env.Error.RequestId);
            }
        }
        catch
        {
            // Ignore non-JSON error body.
        }

        return new PulseHttpException(status, $"http_{status}", $"服务器返回错误（HTTP {status}）");
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
    }
}
