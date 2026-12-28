using System.Collections.Concurrent;
using System.Globalization;
using System.Net.WebSockets;
using LantoChat.Server.Models;
using LantoChat.Server.Storage;
using LantoChat.Server.WebSockets;
using LantoChat.Shared;

namespace LantoChat.Server.Services;

/// <summary>
/// Клиентские сессии и присутствие пользователей.
/// Сессия создаётся при подключении WebSocket, данные машины приходят в hello,
/// IP-адрес берётся из Socket.RemoteEndPoint на сервере.
/// Presence: online (есть активная сессия и активность свежая), away (активность старше away_after_seconds), offline.
/// </summary>
public sealed class SessionService
{
    private readonly SessionRepository _sessions;
    private readonly UserRepository _users;
    private readonly ConnectionManager _connections;
    private readonly SessionsSection _sessionsConfig;
    private readonly PresenceSection _presenceConfig;
    private readonly ILogger<SessionService> _logger;
    private readonly MessageService _messages;
    private readonly GroupRepository _groups;
    private readonly GeneralNotificationSettings _generalNotifications;

    /// <summary>Последний известный presence каждого пользователя (для рассылки только изменений).</summary>
    private readonly ConcurrentDictionary<long, string> _presence = new();

    public SessionService(
        SessionRepository sessions,
        UserRepository users,
        ConnectionManager connections,
        SessionsSection sessionsConfig,
        PresenceSection presenceConfig,
        MessageService messages,
        GroupRepository groups,
        GeneralNotificationSettings generalNotifications,
        ILogger<SessionService> logger)
    {
        _sessions = sessions;
        _users = users;
        _connections = connections;
        _sessionsConfig = sessionsConfig;
        _presenceConfig = presenceConfig;
        _messages = messages;
        _groups = groups;
        _generalNotifications = generalNotifications;
        _logger = logger;
    }

    /// <summary>При старте сервера все сессии из прошлого запуска неактивны (живых соединений нет).</summary>
    public async Task DeactivateAllOnStartupAsync(CancellationToken ct = default)
    {
        await _sessions.DeactivateAllAsync(ct).ConfigureAwait(false);
        _presence.Clear();
    }

    /// <summary>
    /// Создать сессию при подключении WebSocket. Возвращает null, если превышен лимит
    /// max_sessions_per_user (0 — без ограничения).
    /// </summary>
    public async Task<SessionRow?> ConnectAsync(ClientConnection connection, UserRow user, CancellationToken ct = default)
    {
        var max = _sessionsConfig.MaxSessionsPerUser;
        if (max > 0)
        {
            var active = await _sessions.GetActiveCountAsync(user.Id, ct).ConfigureAwait(false);
            if (active >= max)
            {
                _logger.LogInformation("Отклонено подключение {Username}: достигнут лимит сессий ({Max})", user.Username, max);
                return null;
            }
        }

        var now = TimeUtil.NowIso();
        var session = new SessionRow
        {
            Id = Guid.NewGuid().ToString("N"),
            UserId = user.Id,
            IpAddress = connection.RemoteIp,
            ConnectedAt = now,
            LastActivityAt = now,
            IsActive = true
        };
        await _sessions.CreateAsync(session, ct).ConfigureAwait(false);
        connection.SessionId = session.Id;

        var dto = await ToDtoAsync(session, ct).ConfigureAwait(false);
        await _connections.BroadcastAsync(JsonDefaults.Serialize(new { type = WsMessageTypes.SessionConnected, session = dto })).ConfigureAwait(false);
        await UpdatePresenceAsync(user.Id, ct).ConfigureAwait(false);

        _logger.LogInformation("Сессия {SessionId} открыта: {Username} (id={UserId}), IP {Ip}",
            session.Id, user.Username, user.Id, connection.RemoteIp ?? "?");
        return session;
    }

    /// <summary>Обработать hello: сохранить данные машины и разослать обновлённую сессию.</summary>
    public async Task HandleHelloAsync(ClientConnection connection, HelloRequest hello, CancellationToken ct = default)
    {
        if (connection.SessionId is null) return;

        static string? Clip(string? value, int max)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            var trimmed = value.Trim();
            return trimmed.Length > max ? trimmed[..max] : trimmed;
        }

        await _sessions.UpdateMachineInfoAsync(
            connection.SessionId,
            Clip(hello.ComputerName, 128),
            Clip(hello.OsVersion, 128),
            Clip(hello.ClientVersion, 32),
            Clip(hello.Locale, 16),
            connection.RemoteIp,
            ct).ConfigureAwait(false);

        var session = await _sessions.GetByIdAsync(connection.SessionId, ct).ConfigureAwait(false);
        if (session is null) return;

        var dto = await ToDtoAsync(session, ct).ConfigureAwait(false);
        await _connections.BroadcastAsync(JsonDefaults.Serialize(new { type = WsMessageTypes.SessionConnected, session = dto })).ConfigureAwait(false);
    }

    /// <summary>
    /// Heartbeat: если клиент сообщил об активности пользователя (active = true) — обновить
    /// время активности; затем пересчитать presence (away → online или online → away).
    /// При active = false время активности не обновляется: пользователь отошёл (нет ввода &gt; 60 с).
    /// </summary>
    public async Task HeartbeatAsync(ClientConnection connection, bool active = true, CancellationToken ct = default)
    {
        if (connection.SessionId is null) return;
        if (active)
            await _sessions.TouchActivityAsync(connection.SessionId, TimeUtil.NowIso(), ct).ConfigureAwait(false);
        await UpdatePresenceAsync(connection.UserId, ct).ConfigureAwait(false);
    }

    /// <summary>Обработать отключение соединения: закрыть сессию и разослать события.</summary>
    public async Task DisconnectAsync(string? sessionId, long userId, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(sessionId)) return;

        var session = await _sessions.GetByIdAsync(sessionId, ct).ConfigureAwait(false);
        // Если сессия уже деактивирована (например, завершена админом) — повторно не обрабатываем.
        if (session is null || !session.IsActive) return;

        var now = TimeUtil.NowIso();
        await _sessions.DeactivateAsync(sessionId, now, ct).ConfigureAwait(false);
        await _connections.BroadcastAsync(JsonDefaults.Serialize(new { type = WsMessageTypes.SessionDisconnected, sessionId, userId })).ConfigureAwait(false);
        await UpdatePresenceAsync(userId, ct).ConfigureAwait(false);

        _logger.LogInformation("Сессия {SessionId} закрыта (пользователь {UserId})", sessionId, userId);
    }

    /// <summary>Завершить сессию администратором: session_terminated клиенту и закрытие соединения.</summary>
    public async Task<(bool Ok, string? Error)> TerminateAsync(string sessionId, CancellationToken ct = default)
    {
        var session = await _sessions.GetByIdAsync(sessionId, ct).ConfigureAwait(false);
        if (session is null) return (false, ErrorKeys.SessionNotFound);
        if (!session.IsActive) return (true, null);

        var now = TimeUtil.NowIso();
        await _sessions.DeactivateAsync(sessionId, now, ct).ConfigureAwait(false);

        var connection = _connections.FindBySessionId(sessionId);
        if (connection is not null)
        {
            await connection.TrySendAsync(JsonDefaults.Serialize(new
            {
                type = WsMessageTypes.SessionTerminated,
                sessionId,
                reason = "terminated_by_admin"
            })).ConfigureAwait(false);
            // Закрытие сокета — в фоне с таймаутом: не блокируем HTTP-ответ, если клиент
            // не отвечает на close handshake (например, завис или уже отключился).
            _ = CloseInBackgroundAsync(connection);
        }

        await _connections.BroadcastAsync(JsonDefaults.Serialize(new
        {
            type = WsMessageTypes.SessionDisconnected,
            sessionId,
            userId = session.UserId
        })).ConfigureAwait(false);
        await UpdatePresenceAsync(session.UserId, ct).ConfigureAwait(false);

        _logger.LogInformation("Сессия {SessionId} пользователя {UserId} завершена администратором", sessionId, session.UserId);
        return (true, null);
    }

    /// <summary>
    /// Завершить все активные сессии пользователя (например, после смены пароля администратором).
    /// Каждая сессия получает session_terminated, соединение закрывается в фоне.
    /// </summary>
    public async Task<int> TerminateAllForUserAsync(long userId, string? exceptSessionId = null, CancellationToken ct = default)
    {
        var active = await _sessions.GetActiveByUserIdAsync(userId, ct).ConfigureAwait(false);
        var terminated = 0;
        foreach (var session in active)
        {
            ct.ThrowIfCancellationRequested();
            if (session.Id == exceptSessionId) continue;
            var (ok, _) = await TerminateAsync(session.Id, ct).ConfigureAwait(false);
            if (ok) terminated++;
        }
        return terminated;
    }

    /// <summary>Фоновое закрытие сокета завершённой сессии: ждём close handshake не дольше 2 секунд, затем прерываем.</summary>
    private static async Task CloseInBackgroundAsync(ClientConnection connection)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await connection.Socket.CloseAsync(WebSocketCloseStatus.PolicyViolation, "session terminated", cts.Token).ConfigureAwait(false);
        }
        catch
        {
            // Клиент не ответил на close handshake или соединение уже закрыто — принудительно прерываем.
            try { connection.Socket.Abort(); } catch { /* сокет уже освобождён */ }
        }
    }

    /// <summary>Активные сессии (все или одного пользователя).</summary>
    public async Task<List<SessionDto>> GetActiveSessionsAsync(long? userId = null, CancellationToken ct = default)
    {
        var rows = await _sessions.GetActiveAsync(userId, ct).ConfigureAwait(false);
        var list = new List<SessionDto>(rows.Count);
        foreach (var row in rows)
            list.Add(await ToDtoAsync(row, ct).ConfigureAwait(false));
        return list;
    }

    /// <summary>Сессии пользователя (для профиля). includeInactive — включить завершённые.</summary>
    public async Task<List<SessionDto>> GetSessionsAsync(long userId, bool includeInactive = false, CancellationToken ct = default)
    {
        var rows = await _sessions.GetByUserAsync(userId, includeInactive, ct).ConfigureAwait(false);
        var list = new List<SessionDto>(rows.Count);
        foreach (var row in rows)
            list.Add(await ToDtoAsync(row, ct).ConfigureAwait(false));
        return list;
    }

    /// <summary>Все сессии для админ-панели (активные или все, при необходимости — одного пользователя).</summary>
    public async Task<List<SessionDto>> GetAllSessionsAsync(long? userId, bool includeInactive, CancellationToken ct = default)
    {
        var rows = await _sessions.GetAllAsync(userId, includeInactive, ct).ConfigureAwait(false);
        var list = new List<SessionDto>(rows.Count);
        foreach (var row in rows)
            list.Add(await ToDtoAsync(row, ct).ConfigureAwait(false));
        return list;
    }

    /// <summary>Время последней клиентской очистки пользователя.</summary>
    public Task<string?> GetLastCleanupAtAsync(long userId, CancellationToken ct = default) => _sessions.GetLastCleanupAtAsync(userId, ct);

    /// <summary>Зафиксировать время последней клиентской очистки сессии (из cleanup_report).</summary>
    public Task SetLastCleanupAsync(string sessionId, string at, CancellationToken ct = default) => _sessions.SetLastCleanupAsync(sessionId, at, ct);

    /// <summary>Получить сессию по идентификатору.</summary>
    public Task<SessionRow?> GetByIdAsync(string id, CancellationToken ct = default) => _sessions.GetByIdAsync(id, ct);

    /// <summary>Количество активных сессий пользователя.</summary>
    public Task<int> GetActiveSessionCountAsync(long userId, CancellationToken ct = default) => _sessions.GetActiveCountAsync(userId, ct);

    /// <summary>Текущий presence пользователя: online / away / offline.</summary>
    public Task<string> GetPresenceAsync(long userId, CancellationToken ct = default) => ComputePresenceAsync(userId, ct);

    /// <summary>Пользователи, находящиеся online (для счётчика «онлайн: N/M»).</summary>
    public async Task<HashSet<long>> GetOnlineUserIdsAsync(CancellationToken ct = default)
    {
        var active = await _sessions.GetActiveAsync(null, ct).ConfigureAwait(false);
        var awayAfter = TimeSpan.FromSeconds(_presenceConfig.AwayAfterSeconds);
        var now = DateTime.UtcNow;
        var result = new HashSet<long>();
        foreach (var s in active)
        {
            if (now - ParseIso(s.LastActivityAt ?? s.ConnectedAt) <= awayAfter)
                result.Add(s.UserId);
        }
        return result;
    }

    /// <summary>Пересчитать присутствие всех известных пользователей (периодический монитор).</summary>
    public async Task EvaluatePresenceAsync(CancellationToken ct = default)
    {
        var activeUserIds = await _sessions.GetActiveUserIdsAsync(ct).ConfigureAwait(false);
        var all = new HashSet<long>(activeUserIds);
        foreach (var key in _presence.Keys) all.Add(key);

        foreach (var userId in all)
        {
            try
            {
                await UpdatePresenceAsync(userId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Ошибка пересчёта присутствия пользователя {UserId}", userId);
            }
        }
    }

    /// <summary>Вычислить presence по активным сессиям и времени последней активности.</summary>
    private async Task<string> ComputePresenceAsync(long userId, CancellationToken ct)
    {
        var active = await _sessions.GetActiveByUserIdAsync(userId, ct).ConfigureAwait(false);
        if (active.Count == 0) return "offline";

        var awayAfter = TimeSpan.FromSeconds(_presenceConfig.AwayAfterSeconds);
        var now = DateTime.UtcNow;
        var latest = active.Max(s => ParseIso(s.LastActivityAt ?? s.ConnectedAt));
        return now - latest > awayAfter ? "away" : "online";
    }

    /// <summary>Пересчитать presence пользователя и разослать presence_changed, если статус изменился.</summary>
    private async Task UpdatePresenceAsync(long userId, CancellationToken ct)
    {
        var presence = await ComputePresenceAsync(userId, ct).ConfigureAwait(false);
        var previous = _presence.GetOrAdd(userId, _ => "offline");
        if (previous == presence) return;

        _presence[userId] = presence;
        string? lastSeenAt = null;
        if (presence == "offline")
        {
            lastSeenAt = TimeUtil.NowIso();
            await _users.UpdateLastSeenAsync(userId, lastSeenAt, ct).ConfigureAwait(false);
        }

        await _connections.BroadcastAsync(JsonDefaults.Serialize(new
        {
            type = WsMessageTypes.PresenceChanged,
            userId,
            presence,
            lastSeenAt
        })).ConfigureAwait(false);

        // Системные оповещения в общем чате только при смене присутствия:
        // оффлайн → онлайн (подключился) и любой активный статус → оффлайн (отключился).
        if (previous == "offline" && presence != "offline")
            await NotifyGeneralPresenceAsync(userId, SystemEvents.UserConnected, ct).ConfigureAwait(false);
        else if (previous != "offline" && presence == "offline")
            await NotifyGeneralPresenceAsync(userId, SystemEvents.UserDisconnected, ct).ConfigureAwait(false);

        _logger.LogDebug("Присутствие пользователя {UserId}: {Previous} -> {Presence}", userId, previous, presence);
    }

    /// <summary>Создать системное сообщение в общем чате и разослать его участникам.</summary>
    private async Task NotifyGeneralPresenceAsync(long userId, string systemEvent, CancellationToken ct)
    {
        if (!await _generalNotifications.IsEnabledAsync(ct).ConfigureAwait(false)) return;
        var general = await _groups.GetBySystemKeyAsync(GroupService.GeneralSystemKey, ct).ConfigureAwait(false);
        if (general is null) return;

        var message = await _messages.CreateSystemMessageAsync(general.Id, userId, systemEvent, ct).ConfigureAwait(false);
        if (message is null) return;
        var payload = JsonDefaults.Serialize(new { type = WsMessageTypes.MessageNew, message });
        await _connections.BroadcastToGroupAsync(general.Id, payload, ct).ConfigureAwait(false);
    }

    /// <summary>Преобразовать сессию в DTO (с логином и именем пользователя).</summary>
    private async Task<SessionDto> ToDtoAsync(SessionRow s, CancellationToken ct)
    {
        var user = await _users.GetByIdAsync(s.UserId, ct).ConfigureAwait(false);
        return new SessionDto
        {
            Id = s.Id,
            UserId = s.UserId,
            Username = user?.Username,
            DisplayName = user?.DisplayName,
            ComputerName = s.ComputerName,
            IpAddress = s.IpAddress,
            OsVersion = s.OsVersion,
            ClientVersion = s.ClientVersion,
            Locale = s.Locale,
            ConnectedAt = s.ConnectedAt,
            LastActivityAt = s.LastActivityAt,
            IsActive = s.IsActive,
            LastCleanupAt = s.LastCleanupAt
        };
    }

    /// <summary>Разобрать ISO-8601 время; при ошибке — текущее время UTC.</summary>
    private static DateTime ParseIso(string? iso) =>
        DateTime.TryParse(iso, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dt)
            ? dt
            : DateTime.UtcNow;
}
