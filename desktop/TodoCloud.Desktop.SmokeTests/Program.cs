using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TodoCloud.Desktop;

var directory = Directory.CreateTempSubdirectory("TodoCloud-Smoke-");
var path = Path.Combine(directory.FullName, "session.dat");
try
{
    using var handler = new ScriptedHandler();
    CloudApi Start() => new(new HttpClient(handler, disposeHandler: false), new WindowsSessionStore(path));
    using (var api = Start())
    {
        Check(!api.RestoreSession(), "first start");
        await api.LoginAsync("user@example.com", "correct-password");
        Check(api.IsSignedIn && api.Email == "user@example.com" && api.SessionWarning is null, "login session");
    }

    var saved = File.ReadAllBytes(path);
    Check(!Encoding.UTF8.GetString(saved).Contains("user@example.com"), "no plaintext account");
    var json = ProtectedData.Unprotect(saved, "TodoCloud.Desktop/session-v1"u8.ToArray(), DataProtectionScope.CurrentUser);
    Check(!Encoding.UTF8.GetString(json).Contains("correct-password"), "no password in saved session");
    using (var restarted = Start())
    {
        Check(restarted.RestoreSession() && restarted.Email == "user@example.com", "restart without login");
        var ideas = await restarted.ListIdeasAsync();
        Check(ideas.Count == 1 && ideas[0].Id == 42 && ideas[0].Items[0].Content == "细节", "idea response");
    }
    using (var afterRefresh = Start())
    {
        Check(afterRefresh.RestoreSession(), "restart after refresh");
        await afterRefresh.CreateIdeaAsync("新想法");
        await afterRefresh.UpdateIdeaAsync(42, "修改正文");
        await afterRefresh.DeleteIdeaAsync(42);
        await afterRefresh.LogoutAsync();
        Check(!afterRefresh.IsSignedIn && handler.Step == 8, "logout and request sequence");
    }
    using (var loggedOut = Start())
        Check(!loggedOut.RestoreSession() && !File.Exists(path), "logout survives restart");

    foreach (var status in new[] { HttpStatusCode.ServiceUnavailable, HttpStatusCode.Unauthorized })
    {
        File.WriteAllBytes(path, saved);
        using var client = new CloudApi(new HttpClient(new RefreshErrorHandler(status)), new WindowsSessionStore(path));
        Check(client.RestoreSession(), "restore before refresh error");
        await ExpectFailureAsync(() => client.ListIdeasAsync());
        var keep = status == HttpStatusCode.ServiceUnavailable;
        Check(client.IsSignedIn == keep && File.Exists(path) == keep, "only invalid credentials clear session");
    }

    File.WriteAllBytes(path, saved);
    using (var offline = new CloudApi(new HttpClient(new OfflineHandler()), new WindowsSessionStore(path)))
    {
        Check(offline.RestoreSession(), "offline restart");
        await ExpectFailureAsync(() => offline.ListIdeasAsync());
        Check(offline.IsSignedIn && File.ReadAllBytes(path).SequenceEqual(saved), "network failure retains session");
        await offline.LogoutAsync();
        Check(!File.Exists(path) && !offline.IsSignedIn, "offline logout");
    }

    File.WriteAllText(path, "broken");
    using (var corrupt = Start())
    {
        try
        {
            corrupt.RestoreSession();
            throw new Exception("Damaged session unexpectedly accepted");
        }
        catch (CloudApiException)
        {
            Check(!corrupt.IsSignedIn && !File.Exists(path), "damaged credentials discarded");
        }
    }
    using var unwritable = new CloudApi(new HttpClient(new ScriptedHandler()), new WindowsSessionStore(directory.FullName));
    await unwritable.LoginAsync("user@example.com", "correct-password");
    Check(unwritable.IsSignedIn && unwritable.SessionWarning is not null, "storage failure leaves login usable");
}
finally
{
    File.Delete(path);
    directory.Delete();
}

using var invalidApi = new CloudApi(new HttpClient(new InvalidLoginHandler()));
try
{
    await invalidApi.LoginAsync("user@example.com", "wrong-password");
    throw new Exception("Invalid login unexpectedly succeeded");
}
catch (CloudApiException ex)
{
    Check(ex.Message.Contains("邮箱错误或密码错误") && !invalidApi.IsSignedIn, "login error response");
}
Console.WriteLine("CloudApi smoke tests passed: encrypted restart, refresh rotation, inbox CRUD, logout, offline, expired and damaged sessions, storage and login errors.");

static async Task ExpectFailureAsync(Func<Task> action)
{
    try { await action(); }
    catch (CloudApiException) { return; }
    throw new Exception("Expected CloudApiException");
}

static void Check(bool condition, string label)
{
    if (!condition) throw new Exception($"Failed: {label}");
}

sealed class OfflineHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => throw new HttpRequestException("Offline");
}

sealed class RefreshErrorHandler(HttpStatusCode status) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => Task.FromResult(new HttpResponseMessage(request.RequestUri?.AbsolutePath switch
        {
            "/api/v1/ideas" => HttpStatusCode.Unauthorized,
            "/api/v1/auth/refresh" => status,
            _ => throw new Exception("Unexpected request while restoring a session"),
        }));
}

sealed class InvalidLoginHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent("""{"detail":"邮箱错误或密码错误，请检查后重试"}""", Encoding.UTF8, "application/json"),
        });
}

sealed class ScriptedHandler : HttpMessageHandler
{
    public int Step { get; private set; }

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new Exception($"Failed: {label}");
    }

    private static string? JsonValue(string body, string key)
    {
        using var document = JsonDocument.Parse(body);
        return document.RootElement.TryGetProperty(key, out var value) ? value.GetString() : null;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Step++;
        var path = request.RequestUri?.AbsolutePath;
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        switch (Step)
        {
            case 1:
                Check(request.Method == HttpMethod.Post && path == "/api/v1/auth/login" && body.Contains("correct-password"), "login request");
                return Json("""{"access_token":"a1","refresh_token":"r1","user":{"email":"user@example.com"}}""");
            case 2:
                Check(path == "/api/v1/ideas" && request.Headers.Authorization?.Parameter == "a1", "first inbox request");
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            case 3:
                Check(path == "/api/v1/auth/refresh" && body.Contains("r1"), "refresh request");
                return Json("""{"access_token":"a2","refresh_token":"r2","user":{"email":"user@example.com"}}""");
            case 4:
                Check(path == "/api/v1/ideas" && request.Headers.Authorization?.Parameter == "a2", "retried inbox request");
                return Json("""[{"id":42,"content":"一条想法","duration_minutes":30,"start_at":null,"due_at":null,"items":[{"content":"细节"}],"updated_at":"2026-12-11T10:00:00Z"}]""");
            case 5:
                Check(request.Headers.Authorization?.Parameter == "a2", "rotated access token after restart");
                Check(request.Method == HttpMethod.Post && path == "/api/v1/ideas" && JsonValue(body, "content") == "新想法", "create request");
                return Json("{}");
            case 6:
                Check(request.Method == HttpMethod.Patch && path == "/api/v1/ideas/42" && JsonValue(body, "content") == "修改正文" && !body.Contains("items"), "content-only patch");
                return Json("{}");
            case 7:
                Check(request.Method == HttpMethod.Delete && path == "/api/v1/ideas/42", "delete request");
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            case 8:
                Check(request.Method == HttpMethod.Post && path == "/api/v1/auth/logout" && body.Contains("r2"), "logout request");
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            default:
                throw new Exception($"Unexpected request {Step}: {request.Method} {path}");
        }
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };
}
