using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LantoChat.Shared;

namespace LantoChat.Client.Services;

/// <summary>
/// HTTP-клиент REST API LantoChat: аутентификация, пользователи, группы, история сообщений.
/// Все ошибки сервера приходят в едином формате {"error":"ключ"} и превращаются в ApiException.
/// </summary>
public sealed class ApiClient : IDisposable
{
    private readonly HttpClient _http;

    public ApiClient()
    {
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    }

    /// <summary>Базовый адрес сервера, например http://192.168.1.10:7800 (без завершающего слэша).</summary>
    public string BaseUrl { get; private set; } = "";

    /// <summary>Токен доступа (Bearer). Null — анонимные запросы.</summary>
    public string? Token { get; set; }

    /// <summary>Задать адрес сервера (нормализуется: схема http:// добавляется при отсутствии, слэш в конце убирается).</summary>
    public void SetServer(string? url)
    {
        BaseUrl = NormalizeServerUrl(url);
    }

    /// <summary>Нормализовать адрес сервера. Пустой адрес → http://localhost:7800.</summary>
    public static string NormalizeServerUrl(string? url)
    {
        var text = (url ?? "").Trim();
        if (text.Length == 0) text = "http://localhost:7800";
        if (!text.Contains("://", StringComparison.Ordinal)) text = "http://" + text;
        return text.TrimEnd('/');
    }

    /// <summary>Адрес WebSocket-эндпоинта /ws для текущего сервера.</summary>
    public string WebSocketUrl
    {
        get
        {
            var baseUrl = BaseUrl.Length == 0 ? NormalizeServerUrl(null) : BaseUrl;
            var ws = baseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? "wss://" + baseUrl["https://".Length..]
                : baseUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    ? "ws://" + baseUrl["http://".Length..]
                    : baseUrl;
            return ws + Protocol.WebSocketPath;
        }
    }

    // ---------- Аутентификация ----------

    public Task<AuthResponse> RegisterAsync(RegisterRequest request, CancellationToken ct = default) =>
        SendAsync<AuthResponse>(HttpMethod.Post, "/api/auth/register", request, ct);

    public Task<AuthResponse> LoginAsync(LoginRequest request, CancellationToken ct = default) =>
        SendAsync<AuthResponse>(HttpMethod.Post, "/api/auth/login", request, ct);

    public Task LogoutAsync(CancellationToken ct = default) =>
        SendNoContentAsync(HttpMethod.Post, "/api/auth/logout", null, ct);

    // ---------- Пользователи ----------

    public Task<UserDto> GetMeAsync(CancellationToken ct = default) =>
        SendAsync<UserDto>(HttpMethod.Get, "/api/auth/me", null, ct);

    public Task<List<UserDto>> GetUsersAsync(CancellationToken ct = default) =>
        SendAsync<List<UserDto>>(HttpMethod.Get, "/api/users", null, ct);

    /// <summary>Профиль текущего пользователя: данные, активные сессии, сведения об очистке.</summary>
    public Task<UserProfileDto> GetMyProfileAsync(CancellationToken ct = default) =>
        SendAsync<UserProfileDto>(HttpMethod.Get, "/api/users/me/profile", null, ct);

    /// <summary>Профиль пользователя по идентификатору.</summary>
    public Task<UserProfileDto> GetUserProfileAsync(long userId, CancellationToken ct = default) =>
        SendAsync<UserProfileDto>(HttpMethod.Get, $"/api/users/{userId}/profile", null, ct);

    /// <summary>Проверить наличие обновления клиента: GET /api/client/check (426 — версия несовместима).</summary>
    public Task<UpdateCheckResponse> CheckClientUpdateAsync(string currentVersion, CancellationToken ct = default) =>
        SendAsync<UpdateCheckResponse>(HttpMethod.Get,
            $"/api/client/check?current_version={Uri.EscapeDataString(currentVersion)}&locale={Uri.EscapeDataString(MachineInfoProvider.Locale)}",
            null, ct);

    // ---------- Группы и сообщения ----------

    public Task<List<GroupDto>> GetGroupsAsync(CancellationToken ct = default) =>
        SendAsync<List<GroupDto>>(HttpMethod.Get, "/api/groups", null, ct);

    public Task<GroupDto> CreateGroupAsync(string name, CancellationToken ct = default) =>
        SendAsync<GroupDto>(HttpMethod.Post, "/api/groups", new CreateGroupRequest { Name = name }, ct);

    public Task<List<UserDto>> GetGroupMembersAsync(long groupId, CancellationToken ct = default) =>
        SendAsync<List<UserDto>>(HttpMethod.Get, $"/api/groups/{groupId}/members", null, ct);

    /// <summary>История сообщений группы (страница по beforeId; null — последние сообщения).</summary>
    public Task<HistoryResponse> GetHistoryAsync(long groupId, long? beforeId = null, int limit = 50, CancellationToken ct = default)
    {
        var url = $"/api/groups/{groupId}/messages?limit={limit}";
        if (beforeId is long before) url += $"&beforeId={before}";
        return SendAsync<HistoryResponse>(HttpMethod.Get, url, null, ct);
    }

    // ---------- Транспорт ----------

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var response = await SendCoreAsync(method, path, body, ct).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode) throw ToException(text, (int)response.StatusCode);

        try
        {
            var result = JsonSerializer.Deserialize<T>(text, JsonDefaults.Options);
            if (result is null) throw new ApiException(ErrorKeys.InternalError, (int)response.StatusCode);
            return result;
        }
        catch (JsonException)
        {
            throw new ApiException(ErrorKeys.InternalError, (int)response.StatusCode);
        }
    }

    private async Task SendNoContentAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var response = await SendCoreAsync(method, path, body, ct).ConfigureAwait(false);
        if (response.IsSuccessStatusCode) return;
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        throw ToException(text, (int)response.StatusCode);
    }

    private async Task<HttpResponseMessage> SendCoreAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        if (BaseUrl.Length == 0) SetServer(null);

        using var request = new HttpRequestMessage(method, BaseUrl + path);
        if (body is not null)
        {
            var json = JsonSerializer.Serialize(body, body.GetType(), JsonDefaults.Options);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }
        if (!string.IsNullOrEmpty(Token))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);

        try
        {
            return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new ApiException(ErrorKeys.InternalError, 0, ex.Message);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            // Таймаут HttpClient.
            throw new ApiException(ErrorKeys.InternalError, 0, "timeout");
        }
    }

    private static ApiException ToException(string responseText, int statusCode)
    {
        try
        {
            var error = JsonSerializer.Deserialize<ApiErrorResponse>(responseText, JsonDefaults.Options);
            if (error is not null && !string.IsNullOrEmpty(error.Error))
                return new ApiException(error.Error, statusCode, error.Message);
        }
        catch (JsonException)
        {
            // Ответ не JSON — отдаём общую ошибку.
        }
        return new ApiException(ErrorKeys.InternalError, statusCode);
    }

    public void Dispose() => _http.Dispose();
}
