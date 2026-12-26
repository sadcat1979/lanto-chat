using System.Text.Json;
using LantoChat.Shared;

namespace LantoChat.Client.Services;

/// <summary>
/// Обработчик событий синхронизации состояния между сессиями одного пользователя.
/// Сервер рассылает их во все активные сессии (unread_changed, message_read_sync,
/// group_membership_changed, session_connected, session_disconnected), чтобы интерфейс
/// на каждой машине обновлялся без перезапуска и ручного обновления (целевая задержка &lt; 200 мс).
/// Класс не зависит от WPF: события возникают в фоновом потоке WebSocketClient,
/// поэтому подписчик сам маршалит их в UI-поток.
/// </summary>
public sealed class SessionSyncHandler
{
    /// <summary>Изменился счётчик непрочитанных: (groupId, unreadCount).</summary>
    public event Action<long, int>? UnreadChanged;

    /// <summary>Сообщение прочитано в другой сессии пользователя: (groupId, messageId, userId).</summary>
    public event Action<long, long, long>? MessageReadSynced;

    /// <summary>Состав групп или участников изменился: groupId (null — не указан).</summary>
    public event Action<long?>? GroupMembershipChanged;

    /// <summary>Подключилась или отключилась сессия пользователя (session_connected / session_disconnected).</summary>
    public event Action? SessionsChanged;

    /// <summary>
    /// Попробовать обработать WS-сообщение как событие синхронизации сессий.
    /// Возвращает true, если тип события распознан — тогда вызывающему не нужно обрабатывать его самому.
    /// </summary>
    public bool TryHandle(string type, JsonElement root)
    {
        switch (type)
        {
            case WsMessageTypes.UnreadChanged:
                if (TryGetInt64(root, "groupId", out var groupId) && TryGetInt32(root, "unreadCount", out var count))
                    UnreadChanged?.Invoke(groupId, count);
                return true;

            case WsMessageTypes.MessageReadSync:
                if (TryGetInt64(root, "groupId", out var rGroup) && TryGetInt64(root, "messageId", out var rMessage))
                {
                    TryGetInt64(root, "userId", out var rUser);
                    MessageReadSynced?.Invoke(rGroup, rMessage, rUser);
                }
                return true;

            case WsMessageTypes.GroupMembershipChanged:
                long? affectedGroup = TryGetInt64(root, "groupId", out var mGroup) ? mGroup : null;
                GroupMembershipChanged?.Invoke(affectedGroup);
                return true;

            case WsMessageTypes.SessionConnected:
            case WsMessageTypes.SessionDisconnected:
                SessionsChanged?.Invoke();
                return true;

            default:
                return false;
        }
    }

    /// <summary>Прочитать целое число из поля JSON (если поле есть и это число).</summary>
    private static bool TryGetInt64(JsonElement root, string name, out long value)
    {
        value = 0;
        if (!root.TryGetProperty(name, out var el)) return false;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out value)) return true;
        if (el.ValueKind == JsonValueKind.String && long.TryParse(el.GetString(), out value)) return true;
        return false;
    }

    /// <summary>Прочитать целое число из поля JSON (если поле есть и это число).</summary>
    private static bool TryGetInt32(JsonElement root, string name, out int value)
    {
        value = 0;
        if (!TryGetInt64(root, name, out var longValue)) return false;
        value = (int)Math.Clamp(longValue, int.MinValue, int.MaxValue);
        return true;
    }
}
