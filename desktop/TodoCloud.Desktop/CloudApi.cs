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
    private readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);
    private string? _accessToken;
    private string? _refreshToken;

    public string? Email { get; private set; }
    public bool IsSignedIn => _refreshToken is not null;

    public CloudApi(HttpClient? http = null)
    {
        _http = http ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        _http.BaseAddress = new Uri(DefaultBaseUrl);
        _http.Timeout = TimeSpan.FromSeconds(20);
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
        ValidateSession(session);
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
        var refresh = _refreshToken;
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
        if (_accessToken is null) throw new CloudApiException("登录已失效，请重新登录。");
        var response = await SendAsync(requestFactory, _accessToken);
        if (response.StatusCode != HttpStatusCode.Unauthorized) return response;
        response.Dispose();

        if (!await RefreshAsync())
        {
            ClearSession();
            throw new CloudApiException("登录已过期，请重新登录。");
        }
        return await SendAsync(requestFactory, _accessToken);
    }

    private async Task<bool> RefreshAsync()
    {
        if (_refreshToken is null) return false;
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, "auth/refresh")
        {
            Content = JsonContent.Create(new { refresh_token = _refreshToken }),
        });
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) return false;
        await RequireSuccessAsync(response);
        var session = await ReadJsonAsync<TokenResponse>(response)
            ?? throw new CloudApiException("服务器返回了空的续期结果。");
        ValidateSession(session);
        SetSession(session);
        return true;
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
            if (json.RootElement.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String)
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
        _accessToken = session.AccessToken;
        _refreshToken = session.RefreshToken;
        Email = session.User.Email;
    }

    private static void ValidateSession(TokenResponse session)
    {
        if (string.IsNullOrWhiteSpace(session.AccessToken) || string.IsNullOrWhiteSpace(session.RefreshToken)
            || string.IsNullOrWhiteSpace(session.User.Email))
            throw new CloudApiException("服务器返回的登录信息不完整，请稍后重试。");
    }

    private void ClearSession()
    {
        _accessToken = null;
        _refreshToken = null;
        Email = null;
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
