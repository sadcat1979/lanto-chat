using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LantoChat.Shared;

namespace LantoChat.Client.Services;

/// <summary>
/// HTTP-клиент REST API LantoChat: аутентификация, пользователи, группы, история сообщений, файлы.
/// Все ошибки сервера приходят в едином формате {"error":"ключ"} и превращаются в ApiException.
/// </summary>
public sealed class ApiClient : IDisposable
{
    private readonly HttpClient _http;

    /// <summary>Отдельный HttpClient для скачивания файлов: без таймаута на весь запрос (большие файлы).</summary>
    private readonly HttpClient _downloadHttp;

    public ApiClient()
    {
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        _downloadHttp = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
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

    // ---------- Сессии (администратор) ----------

    /// <summary>Список сессий (GET /api/admin/sessions). includeInactive — включая завершённые.</summary>
    public Task<List<SessionDto>> GetAdminSessionsAsync(bool includeInactive = false, long? userId = null, CancellationToken ct = default)
    {
        var query = $"?includeInactive={(includeInactive ? "true" : "false")}" + (userId is long id ? $"&userId={id}" : "");
        return SendAsync<List<SessionDto>>(HttpMethod.Get, "/api/admin/sessions" + query, null, ct);
    }

    /// <summary>Завершить сессию администратором (POST /api/admin/sessions/{id}/terminate).</summary>
    public Task TerminateSessionAsync(string sessionId, CancellationToken ct = default) =>
        SendNoContentAsync(HttpMethod.Post, $"/api/admin/sessions/{Uri.EscapeDataString(sessionId)}/terminate", null, ct);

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

    // ---------- Файлы: чанкованная загрузка и скачивание ----------

    /// <summary>Начать загрузку файла в группу (POST /api/files/uploads).</summary>
    public Task<UploadStartResponse> StartUploadAsync(UploadStartRequest request, CancellationToken ct = default) =>
        SendAsync<UploadStartResponse>(HttpMethod.Post, "/api/files/uploads", request, ct);

    /// <summary>Статус загрузки: какие чанки уже приняты сервером (для докачки).</summary>
    public Task<UploadStatusResponse> GetUploadStatusAsync(string uploadId, CancellationToken ct = default) =>
        SendAsync<UploadStatusResponse>(HttpMethod.Get, $"/api/files/uploads/{Uri.EscapeDataString(uploadId)}", null, ct);

    /// <summary>Загрузить один чанк файла (PUT /api/files/uploads/{id}/chunks/{index}, тело — байты чанка).</summary>
    public async Task<UploadChunkResponse> UploadChunkAsync(string uploadId, int index, byte[] data, CancellationToken ct = default)
    {
        if (BaseUrl.Length == 0) SetServer(null);

        using var request = new HttpRequestMessage(HttpMethod.Put,
            $"{BaseUrl}/api/files/uploads/{Uri.EscapeDataString(uploadId)}/chunks/{index}");
        request.Content = new ByteArrayContent(data);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        if (!string.IsNullOrEmpty(Token))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new ApiException(ErrorKeys.InternalError, 0, ex.Message);
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw ToException(text, (int)response.StatusCode);
            try
            {
                var result = JsonSerializer.Deserialize<UploadChunkResponse>(text, JsonDefaults.Options);
                if (result is null) throw new ApiException(ErrorKeys.InternalError, (int)response.StatusCode);
                return result;
            }
            catch (JsonException)
            {
                throw new ApiException(ErrorKeys.InternalError, (int)response.StatusCode);
            }
        }
    }

    /// <summary>Завершить загрузку: сервер проверит SHA-256 и создаст сообщение с вложением.</summary>
    public Task<MessageDto> CompleteUploadAsync(string uploadId, CancellationToken ct = default) =>
        SendAsync<MessageDto>(HttpMethod.Post, $"/api/files/uploads/{Uri.EscapeDataString(uploadId)}/complete", null, ct);

    /// <summary>
    /// Скачать вложение с докачкой: при наличии .part отправляет Range: bytes=N- и If-Range: "{sha256}".
    /// Если сервер не подтвердил докачку (ответ 200), файл скачивается заново.
    /// По завершении проверяется SHA-256; при несовпадении .part удаляется и выбрасывается ошибка.
    /// progress получает (получено байт, всего байт).
    /// </summary>
    public async Task DownloadAttachmentAsync(long attachmentId, string partPath, long totalSize, string sha256,
        Action<long, long>? progress = null, CancellationToken ct = default)
    {
        if (BaseUrl.Length == 0) SetServer(null);

        var existing = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
        if (totalSize > 0 && existing > totalSize) existing = 0;

        using var request = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/api/files/{attachmentId}");
        if (!string.IsNullOrEmpty(Token))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        if (existing > 0)
        {
            request.Headers.Range = new RangeHeaderValue(existing, null);
            request.Headers.IfRange = new RangeConditionHeaderValue(new EntityTagHeaderValue($"\"{sha256}\""));
        }

        using var response = await _downloadHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw ToException(text, (int)response.StatusCode);
        }

        // 206 Partial Content — продолжаем с существующего .part; иначе (200) качаем с начала.
        var append = response.StatusCode == HttpStatusCode.PartialContent && existing > 0;
        long received = append ? existing : 0;

        await using (var file = new FileStream(partPath, append ? FileMode.Append : FileMode.Create, FileAccess.Write,
                         FileShare.None, 64 * 1024, useAsync: true))
        using (var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        {
            var buffer = new byte[64 * 1024];
            while (true)
            {
                var read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read == 0) break;
                await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                received += read;
                progress?.Invoke(received, totalSize);
            }
            await file.FlushAsync(ct).ConfigureAwait(false);
        }

        // Проверка целостности скачанного файла.
        var actualSha = await ComputeSha256Async(partPath, ct).ConfigureAwait(false);
        if (!string.Equals(actualSha, sha256, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(partPath); } catch { /* временный файл удалится при следующей попытке */ }
            throw new ApiException(ErrorKeys.FileIntegrityFailed, 0);
        }
    }

    /// <summary>
    /// Скачать обновление клиента (GET /api/client/download) с докачкой в .part.
    /// Как и для вложений: Range + If-Range (ETag = SHA-256 файла обновления);
    /// после скачивания SHA-256 сверяется, при несовпадении .part удаляется и бросается FileIntegrityFailed.
    /// </summary>
    public async Task DownloadClientUpdateAsync(string partPath, long totalSize, string sha256,
        Action<long, long>? progress = null, CancellationToken ct = default)
    {
        if (BaseUrl.Length == 0) SetServer(null);

        var existing = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
        if (totalSize > 0 && existing > totalSize) existing = 0;

        using var request = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/api/client/download");
        if (existing > 0)
        {
            request.Headers.Range = new RangeHeaderValue(existing, null);
            request.Headers.IfRange = new RangeConditionHeaderValue(new EntityTagHeaderValue($"\"{sha256}\""));
        }

        using var response = await _downloadHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw ToException(text, (int)response.StatusCode);
        }

        var append = response.StatusCode == HttpStatusCode.PartialContent && existing > 0;
        long received = append ? existing : 0;

        await using (var file = new FileStream(partPath, append ? FileMode.Append : FileMode.Create, FileAccess.Write,
                         FileShare.None, 64 * 1024, useAsync: true))
        using (var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        {
            var buffer = new byte[64 * 1024];
            while (true)
            {
                var read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read == 0) break;
                await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                received += read;
                progress?.Invoke(received, totalSize);
            }
            await file.FlushAsync(ct).ConfigureAwait(false);
        }

        var actualSha = await ComputeSha256Async(partPath, ct).ConfigureAwait(false);
        if (!string.Equals(actualSha, sha256, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(partPath); } catch { /* повреждённый .part удалится при следующей попытке */ }
            throw new ApiException(ErrorKeys.FileIntegrityFailed, 0);
        }
    }

    /// <summary>Вычислить SHA-256 файла (нижний регистр hex).</summary>
    public static async Task<string> ComputeSha256Async(string path, CancellationToken ct = default)
    {
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
        var buffer = new byte[64 * 1024];
        while (true)
        {
            var read = await fs.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0) break;
            hash.AppendData(buffer, 0, read);
        }
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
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

    public void Dispose()
    {
        _http.Dispose();
        _downloadHttp.Dispose();
    }
}
