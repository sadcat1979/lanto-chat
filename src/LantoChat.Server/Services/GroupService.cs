using LantoChat.Server.Storage;
using LantoChat.Server.WebSockets;
using LantoChat.Shared;
using Microsoft.Data.Sqlite;

namespace LantoChat.Server.Services;

/// <summary>
/// Бизнес-логика групп. Системная группа "general" (name = NULL, is_system = 1) создаётся
/// при первом запуске, отображается первой у всех пользователей; её нельзя покинуть,
/// переименовать или удалить.
/// </summary>
public sealed class GroupService
{
    /// <summary>Системный ключ основной группы (клиент локализует её название по этому ключу).</summary>
    public const string GeneralSystemKey = "general";

    private readonly GroupRepository _groups;
    private readonly UserRepository _users;
    private readonly MessageService _messages;
    private readonly ConnectionManager _connections;
    private readonly SessionService _sessions;
    private readonly ReceiptRepository _receipts;
    private readonly SessionSyncService _sync;
    private readonly ILogger<GroupService> _logger;

    public GroupService(
        GroupRepository groups,
        UserRepository users,
        MessageService messages,
        ConnectionManager connections,
        SessionService sessions,
        ReceiptRepository receipts,
        SessionSyncService sync,
        ILogger<GroupService> logger)
    {
        _groups = groups;
        _users = users;
        _messages = messages;
        _connections = connections;
        _sessions = sessions;
        _receipts = receipts;
        _sync = sync;
        _logger = logger;
    }

    /// <summary>Создать системное сообщение группы и разослать его участникам как message_new.</summary>
    private async Task NotifySystemEventAsync(long groupId, long? userId, string systemEvent, CancellationToken ct)
    {
        var message = await _messages.CreateSystemMessageAsync(groupId, userId, systemEvent, ct).ConfigureAwait(false);
        if (message is null) return;
        var payload = JsonDefaults.Serialize(new { type = WsMessageTypes.MessageNew, message });
        await _connections.BroadcastToGroupAsync(groupId, payload, ct).ConfigureAwait(false);
    }

    /// <summary>Создать системную группу, если её ещё нет. Возвращает её идентификатор.</summary>
    public async Task<long> EnsureSystemGroupAsync(CancellationToken ct = default)
    {
        var existing = await _groups.GetBySystemKeyAsync(GeneralSystemKey, ct);
        if (existing is not null) return existing.Id;

        var id = await _groups.CreateAsync(null, GeneralSystemKey, isSystem: true, createdBy: null, TimeUtil.NowIso(), ct);
        _logger.LogInformation("Создана системная группа \"{Key}\" (id={GroupId})", GeneralSystemKey, id);
        return id;
    }

    /// <summary>Добавить пользователя в системную группу (обязательно для каждого пользователя).</summary>
    public async Task AddUserToSystemGroupAsync(long userId, CancellationToken ct = default)
    {
        var systemGroupId = await EnsureSystemGroupAsync(ct);
        var added = await _groups.AddMemberAsync(systemGroupId, userId, TimeUtil.NowIso(), ct);
        if (!added) return;

        // Новый пользователь автоматически попадает в «Общую»: сообщаем всем подключённым
        // клиентам, иначе список участников общего чата остаётся старым до перезапуска.
        var memberIds = await _groups.GetMemberIdsAsync(systemGroupId, ct);
        await _sync.NotifyMembershipChangedAsync(systemGroupId, "member_added", memberIds, userId)
            .ConfigureAwait(false);
    }

    /// <summary>Список групп пользователя (системная всегда первая) с числом участников онлайн.</summary>
    public async Task<List<GroupDto>> ListForUserAsync(long userId, CancellationToken ct = default)
    {
        var rows = await _groups.ListForUserAsync(userId, ct);
        var online = await _sessions.GetOnlineUserIdsAsync(ct);
        var unread = await _receipts.CountUnreadByUserAsync(userId, ct);

        var result = new List<GroupDto>(rows.Count);
        foreach (var row in rows)
        {
            var dto = DtoMapper.ToDto(row);
            var memberIds = await _groups.GetMemberIdsAsync(row.Id, ct);
            if (dto.IsPrivate)
            {
                var partnerId = memberIds.FirstOrDefault(id => id != userId);
                if (partnerId != 0)
                {
                    var partner = await _users.GetByIdAsync(partnerId, ct);
                    dto.PrivatePartnerId = partnerId;
                    dto.PrivatePartnerName = string.IsNullOrEmpty(partner?.DisplayName)
                        ? partner?.Username
                        : partner!.DisplayName;
                }
            }
            dto.OnlineCount = memberIds.Count(online.Contains);
            dto.UnreadCount = unread.GetValueOrDefault(row.Id);
            result.Add(dto);
        }
        return result;
    }

    /// <summary>Получить группу по идентификатору (с проверкой существования).</summary>
    public Task<GroupRow?> GetAsync(long groupId, CancellationToken ct = default) => _groups.GetByIdAsync(groupId, ct);

    /// <summary>Создать обычную группу; создатель автоматически становится участником.</summary>
    public async Task<(GroupDto? Group, string? Error)> CreateAsync(string? name, long creatorId, CancellationToken ct = default)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0) return (null, ErrorKeys.GroupNameRequired);
        if (name.Length > 100) name = name[..100];

        var now = TimeUtil.NowIso();
        var id = await _groups.CreateAsync(name, null, isSystem: false, creatorId, now, ct);
        await _groups.AddMemberAsync(id, creatorId, now, ct);

        // Системное событие о создании группы (видно создателю сразу).
        await NotifySystemEventAsync(id, creatorId, SystemEvents.GroupCreated, ct);

        var row = await _groups.GetByIdAsync(id, ct);
        var dto = DtoMapper.ToDto(row!, memberCount: 1);
        await _sync.NotifyMembershipChangedAsync(id, "created", new[] { creatorId }, creatorId, dto).ConfigureAwait(false);
        return (dto, null);
    }

    /// <summary>Вступить в группу (повторное вступление безопасно).</summary>
    public async Task<string?> JoinAsync(long groupId, long userId, CancellationToken ct = default)
    {
        var group = await _groups.GetByIdAsync(groupId, ct);
        if (group is null) return ErrorKeys.GroupNotFound;
        if (group.IsPrivate) return ErrorKeys.Forbidden;
        var added = await _groups.AddMemberAsync(groupId, userId, TimeUtil.NowIso(), ct);
        if (added)
        {
            await NotifySystemEventAsync(groupId, userId, SystemEvents.UserJoined, ct);
            var memberIds = await _groups.GetMemberIdsAsync(groupId, ct);
            await _sync.NotifyMembershipChangedAsync(groupId, "joined", memberIds, userId).ConfigureAwait(false);
        }
        return null;
    }

    /// <summary>Покинуть группу. Для системной группы запрещено.</summary>
    public async Task<string?> LeaveAsync(long groupId, long userId, CancellationToken ct = default)
    {
        var group = await _groups.GetByIdAsync(groupId, ct);
        if (group is null) return ErrorKeys.GroupNotFound;
        if (group.IsSystem) return ErrorKeys.GroupCannotLeaveSystem;
        if (group.IsPrivate) return ErrorKeys.Forbidden;
        if (!await _groups.IsMemberAsync(groupId, userId, ct)) return ErrorKeys.NotGroupMember;

        await _groups.RemoveMemberAsync(groupId, userId, ct);
        await NotifySystemEventAsync(groupId, userId, SystemEvents.UserLeft, ct);
        var remaining = await _groups.GetMemberIdsAsync(groupId, ct);
        // Событие получают оставшиеся участники и сам вышедший (убирает группу из списка).
        await _sync.NotifyMembershipChangedAsync(groupId, "left", remaining.Append(userId), userId).ConfigureAwait(false);
        return null;
    }

    /// <summary>Переименовать группу. Системную группу переименовать нельзя.</summary>
    public async Task<string?> RenameAsync(long groupId, string? name, CancellationToken ct = default)
    {
        var group = await _groups.GetByIdAsync(groupId, ct);
        if (group is null) return ErrorKeys.GroupNotFound;
        if (group.IsSystem) return ErrorKeys.GroupCannotRenameSystem;
        if (group.IsPrivate) return ErrorKeys.Forbidden;

        name = (name ?? "").Trim();
        if (name.Length == 0) return ErrorKeys.GroupNameRequired;
        if (name.Length > 100) name = name[..100];

        await _groups.UpdateNameAsync(groupId, name, ct);

        var updated = await _groups.GetByIdAsync(groupId, ct);
        var memberIds = await _groups.GetMemberIdsAsync(groupId, ct);
        await _sync.NotifyMembershipChangedAsync(groupId, "renamed", memberIds, null, DtoMapper.ToDto(updated!, memberIds.Count)).ConfigureAwait(false);
        return null;
    }

    /// <summary>Удалить группу. Системную группу удалить нельзя; обычную может удалить админ или создатель.</summary>
    public async Task<string?> DeleteAsync(long groupId, long requesterId, bool isAdmin, CancellationToken ct = default)
    {
        var group = await _groups.GetByIdAsync(groupId, ct);
        if (group is null) return ErrorKeys.GroupNotFound;
        if (group.IsSystem) return ErrorKeys.GroupCannotDeleteSystem;
        if (group.IsPrivate) return ErrorKeys.Forbidden;
        if (!isAdmin && group.CreatedBy != requesterId) return ErrorKeys.Forbidden;

        var memberIds = await _groups.GetMemberIdsAsync(groupId, ct);
        await _groups.DeleteAsync(groupId, ct);
        await _sync.NotifyMembershipChangedAsync(groupId, "deleted", memberIds).ConfigureAwait(false);
        return null;
    }

    /// <summary>Участники группы.</summary>
    public async Task<(List<UserDto>? Members, string? Error)> GetMembersAsync(long groupId, CancellationToken ct = default)
    {
        if (await _groups.GetByIdAsync(groupId, ct) is null) return (null, ErrorKeys.GroupNotFound);

        var ids = await _groups.GetMemberIdsAsync(groupId, ct);
        var result = new List<UserDto>(ids.Count);
        foreach (var id in ids)
        {
            var user = await _users.GetByIdAsync(id, ct);
            if (user is not null)
            {
                var presence = await _sessions.GetPresenceAsync(id, ct).ConfigureAwait(false);
                var activeSessions = await _sessions.GetActiveSessionCountAsync(id, ct).ConfigureAwait(false);
                result.Add(DtoMapper.ToDto(user, presence, activeSessions));
            }
        }
        return (result, null);
    }

    /// <summary>Добавить участника в группу (админ или участник группы).</summary>
    public async Task<string?> AddMemberAsync(long groupId, long userId, CancellationToken ct = default)
    {
        var group = await _groups.GetByIdAsync(groupId, ct);
        if (group is null) return ErrorKeys.GroupNotFound;
        if (group.IsPrivate) return ErrorKeys.Forbidden;
        if (await _users.GetByIdAsync(userId, ct) is null) return ErrorKeys.UserNotFound;
        var added = await _groups.AddMemberAsync(groupId, userId, TimeUtil.NowIso(), ct);
        if (added)
        {
            await NotifySystemEventAsync(groupId, userId, SystemEvents.MemberAdded, ct);
            var memberIds = await _groups.GetMemberIdsAsync(groupId, ct);
            await _sync.NotifyMembershipChangedAsync(groupId, "member_added", memberIds, userId).ConfigureAwait(false);
        }
        return null;
    }

    /// <summary>Исключить участника из группы. Из системной группы исключать нельзя.</summary>
    public async Task<string?> RemoveMemberAsync(long groupId, long userId, CancellationToken ct = default)
    {
        var group = await _groups.GetByIdAsync(groupId, ct);
        if (group is null) return ErrorKeys.GroupNotFound;
        if (group.IsSystem) return ErrorKeys.GroupCannotLeaveSystem;
        if (group.IsPrivate) return ErrorKeys.Forbidden;
        if (!await _groups.IsMemberAsync(groupId, userId, ct)) return ErrorKeys.NotGroupMember;

        await _groups.RemoveMemberAsync(groupId, userId, ct);
        await NotifySystemEventAsync(groupId, userId, SystemEvents.MemberRemoved, ct);
        var remaining = await _groups.GetMemberIdsAsync(groupId, ct);
        await _sync.NotifyMembershipChangedAsync(groupId, "member_removed", remaining.Append(userId), userId).ConfigureAwait(false);
        return null;
    }

    /// <summary>
    /// Открыть приватный чат с пользователем (создать при первом обращении или вернуть существующий).
    /// История сообщений хранится в общей группе-контейнере и доступна с любого устройства.
    /// </summary>
    public async Task<(GroupDto? Group, string? Error)> OpenPrivateAsync(long userId, long partnerId, CancellationToken ct = default)
    {
        if (userId == partnerId) return (null, ErrorKeys.ValidationFailed);
        var partner = await _users.GetByIdAsync(partnerId, ct).ConfigureAwait(false);
        if (partner is null) return (null, ErrorKeys.UserNotFound);

        var low = Math.Min(userId, partnerId);
        var high = Math.Max(userId, partnerId);
        var existing = await _groups.GetPrivateByUsersAsync(low, high, ct).ConfigureAwait(false);
        long groupId;
        if (existing is null)
        {
            try
            {
                groupId = await _groups.CreatePrivateAsync(low, high, userId, TimeUtil.NowIso(), ct).ConfigureAwait(false);
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
            {
                existing = await _groups.GetPrivateByUsersAsync(low, high, ct).ConfigureAwait(false);
                if (existing is null) throw;
                groupId = existing.Id;
            }
        }
        else
        {
            groupId = existing.Id;
        }

        // Повторное открытие возвращает диалог в левый список (история не удаляется и не очищается).
        await _groups.SetPrivateHiddenAsync(userId, groupId, false, ct).ConfigureAwait(false);
        var row = await _groups.GetByIdAsync(groupId, ct).ConfigureAwait(false);
        var memberIds = await _groups.GetMemberIdsAsync(groupId, ct).ConfigureAwait(false);
        var dto = DtoMapper.ToDto(row!, memberIds.Count);
        dto.IsPrivate = true;
        dto.PrivatePartnerId = partnerId;
        dto.PrivatePartnerName = string.IsNullOrEmpty(partner.DisplayName) ? partner.Username : partner.DisplayName;
        var online = await _sessions.GetOnlineUserIdsAsync(ct).ConfigureAwait(false);
        dto.OnlineCount = memberIds.Count(online.Contains);
        await _sync.NotifyMembershipChangedAsync(groupId, "private_opened",
            new[] { userId, partnerId }, userId, dto).ConfigureAwait(false);
        return (dto, null);
    }

    /// <summary>Закрыть приватный чат в списке пользователя (история и членство сохраняются).</summary>
    public async Task<string?> ClosePrivateAsync(long userId, long groupId, CancellationToken ct = default)
    {
        var group = await _groups.GetByIdAsync(groupId, ct).ConfigureAwait(false);
        if (group is null) return ErrorKeys.GroupNotFound;
        if (!group.IsPrivate) return ErrorKeys.Forbidden;
        if (!await _groups.IsMemberAsync(groupId, userId, ct).ConfigureAwait(false)) return ErrorKeys.NotGroupMember;
        await _groups.SetPrivateHiddenAsync(userId, groupId, true, ct).ConfigureAwait(false);
        await _sync.NotifyMembershipChangedAsync(groupId, "private_closed", new[] { userId }, userId).ConfigureAwait(false);
        return null;
    }
}
