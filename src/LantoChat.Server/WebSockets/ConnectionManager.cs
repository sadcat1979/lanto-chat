using System.Collections.Concurrent;
using LantoChat.Server.Storage;

namespace LantoChat.Server.WebSockets;

/// <summary>
/// Реестр активных WebSocket-соединений и адресная рассылка:
/// одному пользователю (во все его сессии) и всем участникам группы.
/// </summary>
public sealed class ConnectionManager
{
    private readonly ConcurrentDictionary<Guid, ClientConnection> _connections = new();
    private readonly GroupRepository _groups;

    public ConnectionManager(GroupRepository groups) => _groups = groups;

    /// <summary>Количество активных соединений.</summary>
    public int Count => _connections.Count;

    /// <summary>Зарегистрировать соединение.</summary>
    public void Add(ClientConnection connection) => _connections[connection.Id] = connection;

    /// <summary>Удалить соединение из реестра и освободить ресурсы.</summary>
    public void Remove(ClientConnection connection)
    {
        _connections.TryRemove(connection.Id, out _);
        connection.Dispose();
    }

    /// <summary>Все активные соединения пользователя (мультилогин — несколько сессий).</summary>
    public List<ClientConnection> GetUserConnections(long userId) =>
        _connections.Values.Where(c => c.UserId == userId).ToList();

    /// <summary>Найти активное соединение по идентификатору серверной сессии.</summary>
    public ClientConnection? FindBySessionId(string sessionId) =>
        _connections.Values.FirstOrDefault(c => c.SessionId == sessionId);

    /// <summary>Отправить сообщение всем активным соединениям (presence_changed, session_connected/disconnected).</summary>
    public async Task BroadcastAsync(string payload)
    {
        foreach (var connection in _connections.Values)
            await connection.TrySendAsync(payload).ConfigureAwait(false);
    }

    /// <summary>Отправить сообщение во все сессии пользователя.</summary>
    public async Task SendToUserAsync(long userId, string payload)
    {
        foreach (var connection in GetUserConnections(userId))
            await connection.TrySendAsync(payload).ConfigureAwait(false);
    }

    /// <summary>Отправить сообщение во все сессии нескольких пользователей (без дублей соединений).</summary>
    public async Task SendToUsersAsync(IEnumerable<long> userIds, string payload)
    {
        var ids = new HashSet<long>(userIds);
        foreach (var connection in _connections.Values.Where(c => ids.Contains(c.UserId)))
            await connection.TrySendAsync(payload).ConfigureAwait(false);
    }

    /// <summary>Разослать сообщение всем участникам группы (включая отправителя).</summary>
    public async Task BroadcastToGroupAsync(long groupId, string payload, CancellationToken ct = default)
    {
        var memberIds = await _groups.GetMemberIdsAsync(groupId, ct).ConfigureAwait(false);
        await SendToUsersAsync(memberIds, payload).ConfigureAwait(false);
    }
}
