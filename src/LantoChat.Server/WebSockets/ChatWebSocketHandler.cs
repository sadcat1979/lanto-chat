using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using LantoChat.Server.Security;
using LantoChat.Server.Services;
using LantoChat.Server.Storage;
using LantoChat.Shared;

namespace LantoChat.Server.WebSockets;

/// <summary>
/// Обработчик WebSocket-эндпоинта /ws: аутентификация по токену из query (?token=...),
/// приём и обработка JSON-сообщений протокола чата.
/// </summary>
public sealed class ChatWebSocketHandler
{
    /// <summary>Максимальный размер одного входящего WS-сообщения, байт.</summary>
    private const int MaxIncomingMessageBytes = 256 * 1024;

    private readonly ConnectionManager _connections;
    private readonly TokenService _tokens;
    private readonly MessageService _messages;
    private readonly ReceiptService _receipts;
    private readonly ReactionService _reactions;
    private readonly SessionService _sessions;
    private readonly SessionSyncService _sync;
    private readonly GroupRepository _groupsRepo;
    private readonly ClientCleanupDispatchService _cleanupDispatch;
    private readonly ILogger<ChatWebSocketHandler> _logger;

    public ChatWebSocketHandler(
        ConnectionManager connections,
        TokenService tokens,
        MessageService messages,
        ReceiptService receipts,
        ReactionService reactions,
        SessionService sessions,
        SessionSyncService sync,
        GroupRepository groupsRepo,
        ClientCleanupDispatchService cleanupDispatch,
        ILogger<ChatWebSocketHandler> logger)
    {
        _connections = connections;
        _tokens = tokens;
        _messages = messages;
        _receipts = receipts;
        _reactions = reactions;
        _sessions = sessions;
        _sync = sync;
        _groupsRepo = groupsRepo;
        _cleanupDispatch = cleanupDispatch;
        _logger = logger;
    }

    /// <summary>Точка входа для HTTP-запроса с Upgrade: websocket.</summary>
    public async Task HandleAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            context.Response.ContentType = "application/json; charset=utf-8";
            await context.Response.WriteAsync(JsonDefaults.Serialize(new ApiErrorResponse { Error = ErrorKeys.ValidationFailed }));
            return;
        }

        var token = context.Request.Query["token"].ToString();
        var user = await _tokens.ValidateAsync(token, context.RequestAborted).ConfigureAwait(false);
        if (user is null)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.ContentType = "application/json; charset=utf-8";
            await context.Response.WriteAsync(JsonDefaults.Serialize(new ApiErrorResponse { Error = ErrorKeys.Unauthorized }));
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
        var connection = new ClientConnection(Guid.NewGuid(), user.Id, user.Username, socket)
        {
            // IP-адрес берётся из сокета на сервере, а не из данных клиента.
            RemoteIp = context.Connection.RemoteIpAddress?.ToString()
        };

        // Создаём серверную сессию; при превышении max_sessions_per_user подключение отклоняется.
        // Регистрируем соединение заранее, чтобы оно не пропустило broadcast'ы, которые
        // ConnectAsync отправляет сразу (session_connected, presence_changed, системное сообщение о входе).
        _connections.Add(connection);
        var session = await _sessions.ConnectAsync(connection, user, context.RequestAborted).ConfigureAwait(false);
        if (session is null)
        {
            await connection.TrySendAsync(JsonDefaults.Serialize(new { type = WsMessageTypes.Error, error = ErrorKeys.SessionLimitReached })).ConfigureAwait(false);
            try
            {
                await connection.Socket.CloseAsync(WebSocketCloseStatus.PolicyViolation, "session limit reached", CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Сокет мог закрыться сам.
            }
            _connections.Remove(connection);
            return;
        }

        _logger.LogInformation("WS подключён: пользователь {Username} (id={UserId}), сессия {SessionId}", user.Username, user.Id, session.Id);

        try
        {
            // Приветствие: клиент узнаёт свой id, идентификатор сессии и версию протокола.
            await connection.TrySendAsync(JsonDefaults.Serialize(new
            {
                type = WsMessageTypes.Welcome,
                userId = user.Id,
                username = user.Username,
                sessionId = session.Id,
                connectionId = connection.Id,
                serverTime = TimeUtil.NowIso(),
                protocolVersion = Protocol.Version
            })).ConfigureAwait(false);

            // Клиентская очистка: актуальный конфиг (cleanup_config_update) и досылка
            // пропущенной очистки по расписанию (cleanup_command), если включено.
            await _cleanupDispatch.OnSessionConnectedAsync(connection, context.RequestAborted).ConfigureAwait(false);

            await ReceiveLoopAsync(connection, context.RequestAborted).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Запрос прерван — штатное завершение.
        }
        catch (WebSocketException ex)
        {
            _logger.LogDebug(ex, "Обрыв WS-соединения {ConnId}", connection.Id);
        }
        finally
        {
            _connections.Remove(connection);
            await _sessions.DisconnectAsync(connection.SessionId, connection.UserId, CancellationToken.None).ConfigureAwait(false);
            _logger.LogInformation("WS отключён: пользователь {Username}, сессия {SessionId}", user.Username, connection.SessionId);
        }
    }

    /// <summary>Цикл чтения сообщений: склеивает фрагменты в одно JSON-сообщение.</summary>
    private async Task ReceiveLoopAsync(ClientConnection connection, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var ms = new MemoryStream();

        while (connection.Socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            WebSocketReceiveResult result;
            do
            {
                result = await connection.Socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await connection.Socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None).ConfigureAwait(false);
                    return;
                }
                ms.Write(buffer, 0, result.Count);
                if (ms.Length > MaxIncomingMessageBytes)
                {
                    await connection.Socket.CloseAsync(WebSocketCloseStatus.MessageTooBig, "too big", CancellationToken.None).ConfigureAwait(false);
                    return;
                }
            } while (!result.EndOfMessage);

            var json = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            ms.SetLength(0);

            await HandleIncomingAsync(connection, json, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Обработка одного входящего JSON-сообщения по его полю "type".</summary>
    private async Task HandleIncomingAsync(ClientConnection connection, string json, CancellationToken ct)
    {
        string type;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("type", out var typeEl))
                return;
            type = typeEl.GetString() ?? "";
        }
        catch (JsonException)
        {
            await SendErrorAsync(connection, ErrorKeys.ValidationFailed).ConfigureAwait(false);
            return;
        }

        switch (type)
        {
            case WsMessageTypes.Ping:
                await connection.TrySendAsync(JsonDefaults.Serialize(new { type = WsMessageTypes.Pong, time = TimeUtil.NowIso() })).ConfigureAwait(false);
                break;

            case WsMessageTypes.SendMessage:
                await HandleSendMessageAsync(connection, json, ct).ConfigureAwait(false);
                break;

            case WsMessageTypes.Ack:
                await HandleAckAsync(connection, json, ct).ConfigureAwait(false);
                break;

            case WsMessageTypes.ReactionToggle:
                await HandleReactionToggleAsync(connection, json, ct).ConfigureAwait(false);
                break;

            case WsMessageTypes.Hello:
                var hello = JsonDefaults.Deserialize<HelloRequest>(json);
                if (hello is not null) await _sessions.HandleHelloAsync(connection, hello, ct).ConfigureAwait(false);
                break;

            case WsMessageTypes.Heartbeat:
                // Клиент передаёт active=false, когда пользователь не вводил данные дольше away_after_seconds.
                var active = true;
                try
                {
                    using var hbDoc = JsonDocument.Parse(json);
                    if (hbDoc.RootElement.TryGetProperty("active", out var activeEl) &&
                        activeEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        active = activeEl.GetBoolean();
                }
                catch (JsonException)
                {
                    // Некорректный JSON heartbeat — считаем пользователя активным.
                }
                await _sessions.HeartbeatAsync(connection, active, ct).ConfigureAwait(false);
                break;

            case WsMessageTypes.CleanupReport:
                var report = JsonDefaults.Deserialize<CleanupReportDto>(json);
                if (report is not null)
                    await _cleanupDispatch.HandleReportAsync(connection, report, ct).ConfigureAwait(false);
                break;

            default:
                _logger.LogDebug("Неизвестный тип WS-сообщения {Type} от {Username}", type, connection.Username);
                break;
        }
    }

    /// <summary>Обработка message_send: сохранить и разослать message_new участникам группы.</summary>
    private async Task HandleSendMessageAsync(ClientConnection connection, string json, CancellationToken ct)
    {
        var request = JsonDefaults.Deserialize<MessageSendRequest>(json);
        if (request is null)
        {
            await SendErrorAsync(connection, ErrorKeys.ValidationFailed).ConfigureAwait(false);
            return;
        }

        var (message, error) = await _messages.SendTextAsync(connection.UserId, request.GroupId, request.Text, request.ClientMessageId, ct).ConfigureAwait(false);
        if (error is not null)
        {
            await connection.TrySendAsync(JsonDefaults.Serialize(new
            {
                type = WsMessageTypes.Error,
                error,
                clientMessageId = request.ClientMessageId
            })).ConfigureAwait(false);
            return;
        }

        var payload = JsonDefaults.Serialize(new { type = WsMessageTypes.MessageNew, message });
        await _connections.BroadcastToGroupAsync(request.GroupId, payload, ct).ConfigureAwait(false);

        // Счётчик непрочитанных изменился у всех получателей, кроме отправителя:
        // unread_changed уходит во все сессии каждого получателя.
        var memberIds = await _groupsRepo.GetMemberIdsAsync(request.GroupId, ct).ConfigureAwait(false);
        await _sync.NotifyNewMessageUnreadAsync(request.GroupId, memberIds, connection.UserId, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Обработка ack: подтверждение delivered/read. При изменении статусов участникам группы
    /// рассылается message_status_changed с полным списком статусов сообщения и агрегатом.
    /// </summary>
    private async Task HandleAckAsync(ClientConnection connection, string json, CancellationToken ct)
    {
        var request = JsonDefaults.Deserialize<AckRequest>(json);
        if (request is null) return;

        var result = await _receipts.AckAsync(connection.UserId, request.MessageId, request.Status, ct).ConfigureAwait(false);
        if (result.Error is not null)
        {
            await SendErrorAsync(connection, result.Error).ConfigureAwait(false);
            return;
        }
        if (!result.Changed || result.Receipts is null) return;

        var payload = JsonDefaults.Serialize(new
        {
            type = WsMessageTypes.MessageStatusChanged,
            messageId = request.MessageId,
            groupId = result.GroupId,
            receipts = result.Receipts.Select(r => new { userId = r.UserId, status = r.Status, updatedAt = r.UpdatedAt }).ToList(),
            status = result.Aggregate
        });
        await _connections.BroadcastToGroupAsync(result.GroupId, payload, ct).ConfigureAwait(false);

        // Синхронизация прочтения между сессиями пользователя и пересчёт непрочитанных.
        if (string.Equals(request.Status, "read", StringComparison.OrdinalIgnoreCase))
        {
            await _sync.NotifyMessageReadAsync(connection.UserId, result.GroupId, request.MessageId).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Обработка reaction_toggle: переключить реакцию и разослать reaction_changed участникам группы
    /// (список реакций с userIds — клиент сам вычисляет, какие реакции его).
    /// </summary>
    private async Task HandleReactionToggleAsync(ClientConnection connection, string json, CancellationToken ct)
    {
        var request = JsonDefaults.Deserialize<ReactionToggleRequest>(json);
        if (request is null) return;

        var result = await _reactions.ToggleAsync(connection.UserId, request.MessageId, request.Emoji, ct).ConfigureAwait(false);
        if (result.Error is not null)
        {
            await SendErrorAsync(connection, result.Error).ConfigureAwait(false);
            return;
        }

        var payload = JsonDefaults.Serialize(new
        {
            type = WsMessageTypes.ReactionChanged,
            messageId = request.MessageId,
            groupId = result.GroupId,
            reactions = result.Reactions
        });
        await _connections.BroadcastToGroupAsync(result.GroupId, payload, ct).ConfigureAwait(false);
    }

    /// <summary>Отправить ошибку в формате WS-протокола.</summary>
    private static Task SendErrorAsync(ClientConnection connection, string errorKey) =>
        connection.TrySendAsync(JsonDefaults.Serialize(new { type = WsMessageTypes.Error, error = errorKey }));
}
