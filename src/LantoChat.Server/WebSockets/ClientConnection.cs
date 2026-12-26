using System.Net.WebSockets;
using System.Text;

namespace LantoChat.Server.WebSockets;

/// <summary>
/// Одно активное WebSocket-соединение клиента. Отправка защищена семафором,
/// так как WebSocket не допускает параллельных SendAsync из разных потоков.
/// </summary>
public sealed class ClientConnection : IDisposable
{
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    public ClientConnection(Guid id, long userId, string username, WebSocket socket)
    {
        Id = id;
        UserId = userId;
        Username = username;
        Socket = socket;
    }

    /// <summary>Уникальный идентификатор соединения.</summary>
    public Guid Id { get; }

    /// <summary>Идентификатор пользователя-владельца соединения.</summary>
    public long UserId { get; }

    /// <summary>Логин пользователя.</summary>
    public string Username { get; }

    /// <summary>WebSocket-сокет.</summary>
    public WebSocket Socket { get; }

    /// <summary>Время установки соединения (UTC).</summary>
    public DateTime ConnectedAtUtc { get; } = DateTime.UtcNow;

    /// <summary>Идентификатор серверной сессии (заполняется SessionService на этапе 6).</summary>
    public string? SessionId { get; set; }

    /// <summary>IP-адрес клиента, взятый из Socket.RemoteEndPoint на сервере.</summary>
    public string? RemoteIp { get; set; }

    /// <summary>Отправить текстовое сообщение. Возвращает false, если соединение уже закрыто.</summary>
    public async Task<bool> TrySendAsync(string payload)
    {
        if (Socket.State != WebSocketState.Open) return false;
        await _sendLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Socket.State != WebSocketState.Open) return false;
            var bytes = Encoding.UTF8.GetBytes(payload);
            await Socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None)
                .ConfigureAwait(false);
            return true;
        }
        catch
        {
            // Соединение оборвалось — вызывающий код не должен падать из-за этого.
            return false;
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public void Dispose() => _sendLock.Dispose();
}
