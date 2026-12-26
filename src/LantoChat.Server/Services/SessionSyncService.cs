using LantoChat.Server.Storage;
using LantoChat.Server.WebSockets;
using LantoChat.Shared;

namespace LantoChat.Server.Services;

/// <summary>
/// Синхронизация состояния между всеми сессиями пользователя (мультилогин):
/// message_read_sync — одна сессия прочитала сообщение, остальные снимают непрочитанное;
/// unread_changed — изменился счётчик непрочитанных по группе;
/// group_membership_changed — изменился состав групп (создание, удаление, вход, выход, переименование).
/// События отправляются немедленно (без опроса), задержка — единицы миллисекунд.
/// </summary>
public sealed class SessionSyncService
{
    private readonly ReceiptRepository _receipts;
    private readonly ConnectionManager _connections;

    public SessionSyncService(ReceiptRepository receipts, ConnectionManager connections)
    {
        _receipts = receipts;
        _connections = connections;
    }

    /// <summary>
    /// Сессия пользователя прочитала сообщение: разослать message_read_sync во все его сессии
    /// и обновить счётчик непрочитанных (unread_changed).
    /// </summary>
    public async Task NotifyMessageReadAsync(long userId, long groupId, long messageId)
    {
        var payload = JsonDefaults.Serialize(new
        {
            type = WsMessageTypes.MessageReadSync,
            groupId,
            messageId,
            userId
        });
        await _connections.SendToUserAsync(userId, payload).ConfigureAwait(false);
        await NotifyUnreadForGroupAsync(userId, groupId).ConfigureAwait(false);
    }

    /// <summary>Пересчитать непрочитанные по группе и разослать unread_changed во все сессии пользователя.</summary>
    public async Task NotifyUnreadForGroupAsync(long userId, long groupId, CancellationToken ct = default)
    {
        var unread = await _receipts.CountUnreadAsync(userId, groupId, ct).ConfigureAwait(false);
        var payload = JsonDefaults.Serialize(new
        {
            type = WsMessageTypes.UnreadChanged,
            groupId,
            unreadCount = unread
        });
        await _connections.SendToUserAsync(userId, payload).ConfigureAwait(false);
    }

    /// <summary>После нового сообщения: всем получателям (кроме отправителя) — unread_changed.</summary>
    public async Task NotifyNewMessageUnreadAsync(long groupId, IEnumerable<long> memberIds, long senderId, CancellationToken ct = default)
    {
        foreach (var userId in memberIds.Distinct())
        {
            if (userId == senderId) continue;
            await NotifyUnreadForGroupAsync(userId, groupId, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Разослать group_membership_changed указанным получателям.
    /// action: created / deleted / joined / left / member_added / member_removed / renamed.
    /// </summary>
    public async Task NotifyMembershipChangedAsync(
        long groupId,
        string action,
        IEnumerable<long> recipientIds,
        long? affectedUserId = null,
        GroupDto? group = null)
    {
        var payload = JsonDefaults.Serialize(new
        {
            type = WsMessageTypes.GroupMembershipChanged,
            groupId,
            action,
            userId = affectedUserId,
            group
        });
        await _connections.SendToUsersAsync(recipientIds, payload).ConfigureAwait(false);
    }
}
