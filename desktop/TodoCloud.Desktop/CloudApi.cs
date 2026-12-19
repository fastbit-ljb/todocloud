using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TodoCloud.Desktop;

public sealed class CloudApi : IDisposable
{
    public const string DefaultBaseUrl = "https://jiabocloud.xyz/api/v1/";

    private readonly HttpClient _http;
    private readonly WindowsSessionStore? _store;
    private readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);
    private TokenResponse? _session;

    public string? Email => _session?.User.Email;
    public bool IsSignedIn => _session is not null;
    public string? SessionWarning { get; private set; }

    public CloudApi(HttpClient? http = null, WindowsSessionStore? store = null)
    {
        _store = store;
        _http = http ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        _http.BaseAddress = new Uri(DefaultBaseUrl);
        _http.Timeout = TimeSpan.FromSeconds(20);
    }

    public bool RestoreSession()
    {
        var session = _store?.Load();
        if (session is null) return false;
        if (!IsValid(session))
        {
            ClearSession();
            throw new CloudApiException("保存的登录信息不完整，请重新登录。");
        }
        _session = session;
        return true;
    }

    public async Task LoginAsync(string email, string password)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, "auth/login")
        {
            Content = JsonContent.Create(new { email, password }),
        });
        await RequireSuccessAsync(response);
        var session = await ReadJsonAsync<TokenResponse>(response)
            ?? throw new CloudApiException("服务器返回了空的登录结果。");
        SetSession(session);
    }

    public async Task<IReadOnlyList<InboxIdea>> ListIdeasAsync()
    {
        using var response = await SendAuthorizedAsync(() => new HttpRequestMessage(HttpMethod.Get, "ideas"));
        await RequireSuccessAsync(response);
        return await ReadJsonAsync<List<InboxIdea>>(response)
            ?? throw new CloudApiException("服务器返回了空的收件匣。");
    }

    public async Task CreateIdeaAsync(string content)
    {
        using var response = await SendAuthorizedAsync(() => new HttpRequestMessage(HttpMethod.Post, "ideas")
        {
            Content = JsonContent.Create(new { content }),
        });
        await RequireSuccessAsync(response);
    }

    public async Task UpdateIdeaAsync(long id, string content)
    {
        using var response = await SendAuthorizedAsync(() => new HttpRequestMessage(HttpMethod.Patch, $"ideas/{id}")
        {
            Content = JsonContent.Create(new { content }),
        });
        await RequireSuccessAsync(response);
    }

    public async Task DeleteIdeaAsync(long id)
    {
        using var response = await SendAuthorizedAsync(() => new HttpRequestMessage(HttpMethod.Delete, $"ideas/{id}"));
        await RequireSuccessAsync(response);
    }

    public async Task LogoutAsync()
    {
        var refresh = _session?.RefreshToken;
        ClearSession();
        if (refresh is null) return;
        try
        {
            using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, "auth/logout")
            {
                Content = JsonContent.Create(new { refresh_token = refresh }),
            });
        }
        catch (CloudApiException) { /* Local logout still succeeds when offline. */ }
    }

    private async Task<HttpResponseMessage> SendAuthorizedAsync(Func<HttpRequestMessage> requestFactory)
    {
        if (_session is null) throw new CloudApiException("登录已失效，请重新登录。");
        var response = await SendAsync(requestFactory, _session.AccessToken);
        if (response.StatusCode != HttpStatusCode.Unauthorized) return response;
        response.Dispose();

        await RefreshAsync(_session.RefreshToken);
        response = await SendAsync(requestFactory, _session.AccessToken);
        if (response.StatusCode != HttpStatusCode.Unauthorized) return response;
        response.Dispose();
        ClearSession();
        throw new CloudApiException("登录已失效，请重新登录。");
    }

    private async Task RefreshAsync(string refresh)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, "auth/refresh")
        {
            Content = JsonContent.Create(new { refresh_token = refresh }),
        });
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            ClearSession();
            throw new CloudApiException("登录已过期，请重新登录。");
        }
        await RequireSuccessAsync(response);
        var session = await ReadJsonAsync<TokenResponse>(response)
            ?? throw new CloudApiException("服务器返回了空的续期结果。");
        SetSession(session);
    }

    private async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> requestFactory, string? bearer = null)
    {
        try
        {
            using var request = requestFactory();
            if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            return await _http.SendAsync(request);
        }
        catch (HttpRequestException ex)
        {
            throw new CloudApiException("无法连接 TodoCloud 云端，请检查网络后重试。", ex);
        }
        catch (TaskCanceledException ex)
        {
            throw new CloudApiException("连接云端超时，请稍后重试。", ex);
        }
    }

    private static async Task RequireSuccessAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        var message = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "账号或密码错误，或登录已过期。",
            HttpStatusCode.Forbidden => "当前账号没有执行此操作的权限。",
            HttpStatusCode.NotFound => "这条想法已不存在，请刷新收件匣。",
            HttpStatusCode.TooManyRequests => "操作太频繁，请稍后重试。",
            _ => $"云端请求失败（{(int)response.StatusCode}）。",
        };
        try
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if (json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String)
                message = detail.GetString() ?? message;
        }
        catch (JsonException) { /* Keep the status-based message. */ }
        throw new CloudApiException(message);
    }

    private async Task<T?> ReadJsonAsync<T>(HttpResponseMessage response)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(_json);
        }
        catch (JsonException ex)
        {
            throw new CloudApiException("云端返回的数据格式不正确，请稍后重试。", ex);
        }
    }

    private void SetSession(TokenResponse session)
    {
        if (!IsValid(session))
            throw new CloudApiException("服务器返回的登录信息不完整，请稍后重试。");
        _session = session;
        SessionWarning = _store?.TrySave(session) == false
            ? "无法保存登录状态，下次打开时可能需要重新登录。" : null;
    }

    private static bool IsValid(TokenResponse session) =>
        !string.IsNullOrWhiteSpace(session.AccessToken) && !string.IsNullOrWhiteSpace(session.RefreshToken)
        && !string.IsNullOrWhiteSpace(session.User?.Email);

    private void ClearSession()
    {
        _session = null;
        SessionWarning = _store?.TryClear() == false
            ? "未能删除本机登录信息，请检查文件权限，避免下次打开时自动登录。" : null;
    }

    public void Dispose() => _http.Dispose();
}

public sealed class CloudApiException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class TokenResponse
{
    [JsonPropertyName("access_token")] public string AccessToken { get; set; } = "";
    [JsonPropertyName("refresh_token")] public string RefreshToken { get; set; } = "";
    [JsonPropertyName("user")] public Account User { get; set; } = new();
}

public sealed class Account
{
    [JsonPropertyName("email")] public string Email { get; set; } = "";
}

public sealed class InboxIdea
{
    [JsonPropertyName("id")] public long Id { get; set; }
    [JsonPropertyName("content")] public string Content { get; set; } = "";
    [JsonPropertyName("duration_minutes")] public int? DurationMinutes { get; set; }
    [JsonPropertyName("start_at")] public string? StartAt { get; set; }
    [JsonPropertyName("due_at")] public string? DueAt { get; set; }
    [JsonPropertyName("items")] public List<IdeaItem> Items { get; set; } = [];
    [JsonPropertyName("updated_at")] public string? UpdatedAt { get; set; }
}

public sealed class IdeaItem
{
    [JsonPropertyName("content")] public string Content { get; set; } = "";
}
