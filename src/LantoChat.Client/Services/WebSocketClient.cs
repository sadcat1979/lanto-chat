using System.Collections.Concurrent;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using LantoChat.Shared;

namespace LantoChat.Client.Services;

/// <summary>
/// WebSocket-клиент чата: подключение к /ws?token=..., приём и отправка JSON-сообщений протокола,
/// handshake hello, heartbeat каждые 15 с, автопереподключение с экспоненциальной задержкой (1 → 30 с)
/// и очередь исходящих сообщений (message_send), отправляемых после восстановления соединения.
/// </summary>
public sealed class WebSocketClient : IAsyncDisposable
{
    /// <summary>Максимальный размер одного входящего сообщения, байт.</summary>
    private const int MaxIncomingBytes = 1024 * 1024;

    private static readonly TimeSpan MinReconnectDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxReconnectDelay = TimeSpan.FromSeconds(30);

    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly ConcurrentQueue<string> _outbox = new();

    private ClientWebSocket? _socket;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private string _wsUrl = "";
    private string _token = "";
    private int _reconnectDelaySeconds = 1;
    private volatile bool _connected;
    private volatile bool _terminated;

    /// <summary>Есть ли открытое соединение.</summary>
    public bool IsConnected => _connected;

    /// <summary>Идентификатор серверной сессии (из welcome).</summary>
    public string? SessionId { get; private set; }

    /// <summary>Сессия завершена администратором — переподключение не выполняется.</summary>
    public bool IsTerminated => _terminated;

    /// <summary>Соединение установлено (и отправлен hello).</summary>
    public event Action? Connected;

    /// <summary>Соединение потеряно.</summary>
    public event Action? Disconnected;

    /// <summary>Получено WS-сообщение: тип (поле "type") и корневой JSON-элемент.</summary>
    public event Action<string, JsonElement>? MessageReceived;

    /// <summary>Сессия завершена администратором (session_terminated).</summary>
    public event Action? SessionTerminated;

    /// <summary>Запустить фоновый цикл подключения (возвращается сразу, не дожидаясь соединения).</summary>
    public Task StartAsync(string wsUrl, string token)
    {
        _wsUrl = wsUrl;
        _token = token;
        _terminated = false;
        _reconnectDelaySeconds = 1;

        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => RunAsync(_cts.Token));
        return Task.CompletedTask;
    }

    /// <summary>Остановить клиент: отменить переподключение и закрыть соединение.</summary>
    public async Task StopAsync()
    {
        var cts = _cts;
        _cts = null;
        if (cts is null) return;

        try { cts.Cancel(); } catch { /* уже отменён */ }

        var socket = _socket;
        if (socket is not null && socket.State == WebSocketState.Open)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", timeout.Token).ConfigureAwait(false);
            }
            catch
            {
                // Соединение могло закрыться само.
            }
        }

        var loop = _loop;
        if (loop is not null)
        {
            try { await loop.ConfigureAwait(false); } catch { /* цикл уже завершён */ }
        }
        _loop = null;
        cts.Dispose();
    }

    /// <summary>
    /// Отправить JSON-сообщение. Если соединения нет и queueIfOffline = true (для message_send),
    /// сообщение попадёт в очередь и уйдёт после переподключения.
    /// </summary>
    public async Task<bool> SendAsync(object payload, bool queueIfOffline = false)
    {
        var json = JsonDefaults.Serialize(payload);
        var socket = _socket;
        if (socket is null || socket.State != WebSocketState.Open)
        {
            if (queueIfOffline) _outbox.Enqueue(json);
            return false;
        }

        try
        {
            await SendRawAsync(socket, json, CancellationToken.None).ConfigureAwait(false);
            return true;
        }
        catch
        {
            if (queueIfOffline) _outbox.Enqueue(json);
            return false;
        }
    }

    /// <summary>Отправить готовую JSON-строку (используется сервисами, собирающими payload сами).</summary>
    public Task<bool> SendJsonAsync(string json, bool queueIfOffline = false)
    {
        var socket = _socket;
        if (socket is null || socket.State != WebSocketState.Open)
        {
            if (queueIfOffline) _outbox.Enqueue(json);
            return Task.FromResult(false);
        }
        return SendRawWithFallbackAsync(socket, json, queueIfOffline);
    }

    private async Task<bool> SendRawWithFallbackAsync(ClientWebSocket socket, string json, bool queueIfOffline)
    {
        try
        {
            await SendRawAsync(socket, json, CancellationToken.None).ConfigureAwait(false);
            return true;
        }
        catch
        {
            if (queueIfOffline) _outbox.Enqueue(json);
            return false;
        }
    }

    // ---------- Фоновый цикл подключения ----------

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && !_terminated)
        {
            ClientWebSocket? socket = null;
            try
            {
                socket = new ClientWebSocket();
                socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);

                var uri = new Uri($"{_wsUrl}?token={Uri.EscapeDataString(_token)}");
                await socket.ConnectAsync(uri, ct).ConfigureAwait(false);

                _socket = socket;
                _reconnectDelaySeconds = 1;

                // Handshake: данные машины (сервер разошлёт session_connected с этой информацией).
                await SendRawAsync(socket, JsonDefaults.Serialize(new
                {
                    type = WsMessageTypes.Hello,
                    computerName = MachineInfoProvider.ComputerName,
                    osVersion = MachineInfoProvider.OsVersion,
                    clientVersion = MachineInfoProvider.ClientVersion,
                    locale = MachineInfoProvider.Locale
                }), ct).ConfigureAwait(false);

                // Сообщения, накопленные в очереди за время обрыва.
                await FlushOutboxAsync(socket, ct).ConfigureAwait(false);

                _connected = true;
                Connected?.Invoke();

                using var heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var heartbeatTask = HeartbeatLoopAsync(socket, heartbeatCts.Token);

                await ReceiveLoopAsync(socket, ct).ConfigureAwait(false);
                heartbeatCts.Cancel();
                try { await heartbeatTask.ConfigureAwait(false); } catch { /* цикл heartbeat завершён */ }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                // Ошибка подключения или обрыв — переподключаемся ниже.
            }
            finally
            {
                if (_connected)
                {
                    _connected = false;
                    Disconnected?.Invoke();
                }
                _socket = null;
                socket?.Dispose();
            }

            if (ct.IsCancellationRequested || _terminated) break;

            // Экспоненциальная задержка перед следующей попыткой: 1, 2, 4, ... до 30 с.
            var delay = TimeSpan.FromSeconds(_reconnectDelaySeconds);
            _reconnectDelaySeconds = Math.Min(_reconnectDelaySeconds * 2, (int)MaxReconnectDelay.TotalSeconds);
            if (delay < MinReconnectDelay) delay = MinReconnectDelay;

            try
            {
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>
    /// Отправка heartbeat каждые Protocol.HeartbeatIntervalSeconds (15 с).
    /// Поле active отражает активность пользователя (GetLastInputInfo): при отсутствии ввода
    /// дольше Protocol.AwayAfterSeconds сервер переводит присутствие в away.
    /// </summary>
    private static async Task HeartbeatLoopAsync(ClientWebSocket socket, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Protocol.HeartbeatIntervalSeconds));
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            if (socket.State != WebSocketState.Open) return;
            try
            {
                var payload = JsonDefaults.Serialize(new
                {
                    type = WsMessageTypes.Heartbeat,
                    active = ActivityMonitor.IsUserActive()
                });
                var bytes = Encoding.UTF8.GetBytes(payload);
                await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
            }
            catch
            {
                // Обрыв — ReceiveLoop зафиксирует закрытие и запустит переподключение.
                return;
            }
        }
    }

    /// <summary>Чтение сообщений: склейка фрагментов, разбор JSON, вызов MessageReceived.</summary>
    private async Task ReceiveLoopAsync(ClientWebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var ms = new MemoryStream();

        while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    // Если сервер сам инициировал закрытие (например, session limit / terminated) — выходим.
                    return;
                }
                ms.Write(buffer, 0, result.Count);
                if (ms.Length > MaxIncomingBytes)
                {
                    return;
                }
            } while (!result.EndOfMessage);

            var json = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            ms.SetLength(0);

            HandleIncoming(json);
        }
    }

    private void HandleIncoming(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
            if (!doc.RootElement.TryGetProperty("type", out var typeEl)) return;
            var type = typeEl.GetString() ?? "";

            if (type == WsMessageTypes.Welcome && doc.RootElement.TryGetProperty("sessionId", out var sessionEl))
                SessionId = sessionEl.GetString();

            if (type == WsMessageTypes.SessionTerminated)
            {
                _terminated = true;
                SessionTerminated?.Invoke();
            }

            MessageReceived?.Invoke(type, doc.RootElement.Clone());
        }
        catch (JsonException)
        {
            // Некорректное сообщение от сервера игнорируем.
        }
    }

    private async Task SendRawAsync(ClientWebSocket socket, string json, CancellationToken ct)
    {
        await _sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var bytes = Encoding.UTF8.GetBytes(json);
            await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task FlushOutboxAsync(ClientWebSocket socket, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _outbox.TryDequeue(out var json))
        {
            try
            {
                await SendRawAsync(socket, json, ct).ConfigureAwait(false);
            }
            catch
            {
                // Не удалось отправить — возвращаем в очередь и выходим (повторим после переподключения).
                _outbox.Enqueue(json);
                return;
            }
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
}
