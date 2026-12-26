using LantoChat.Server.Storage;
using LantoChat.Server.WebSockets;
using LantoChat.Shared;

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
    private readonly ILogger<GroupService> _logger;

    public GroupService(GroupRepository groups, UserRepository users, MessageService messages, ConnectionManager connections, SessionService sessions, ILogger<GroupService> logger)
    {
        _groups = groups;
        _users = users;
        _messages = messages;
        _connections = connections;
        _sessions = sessions;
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
        await _groups.AddMemberAsync(systemGroupId, userId, TimeUtil.NowIso(), ct);
    }

    /// <summary>Список групп пользователя (системная всегда первая) с числом участников онлайн.</summary>
    public async Task<List<GroupDto>> ListForUserAsync(long userId, CancellationToken ct = default)
    {
        var rows = await _groups.ListForUserAsync(userId, ct);
        var online = await _sessions.GetOnlineUserIdsAsync(ct);

        var result = new List<GroupDto>(rows.Count);
        foreach (var row in rows)
        {
            var dto = DtoMapper.ToDto(row);
            var memberIds = await _groups.GetMemberIdsAsync(row.Id, ct);
            dto.OnlineCount = memberIds.Count(online.Contains);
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
        return (DtoMapper.ToDto(row!, memberCount: 1), null);
    }

    /// <summary>Вступить в группу (повторное вступление безопасно).</summary>
    public async Task<string?> JoinAsync(long groupId, long userId, CancellationToken ct = default)
    {
        if (await _groups.GetByIdAsync(groupId, ct) is null) return ErrorKeys.GroupNotFound;
        var added = await _groups.AddMemberAsync(groupId, userId, TimeUtil.NowIso(), ct);
        if (added) await NotifySystemEventAsync(groupId, userId, SystemEvents.UserJoined, ct);
        return null;
    }

    /// <summary>Покинуть группу. Для системной группы запрещено.</summary>
    public async Task<string?> LeaveAsync(long groupId, long userId, CancellationToken ct = default)
    {
        var group = await _groups.GetByIdAsync(groupId, ct);
        if (group is null) return ErrorKeys.GroupNotFound;
        if (group.IsSystem) return ErrorKeys.GroupCannotLeaveSystem;
        if (!await _groups.IsMemberAsync(groupId, userId, ct)) return ErrorKeys.NotGroupMember;

        await _groups.RemoveMemberAsync(groupId, userId, ct);
        await NotifySystemEventAsync(groupId, userId, SystemEvents.UserLeft, ct);
        return null;
    }

    /// <summary>Переименовать группу. Системную группу переименовать нельзя.</summary>
    public async Task<string?> RenameAsync(long groupId, string? name, CancellationToken ct = default)
    {
        var group = await _groups.GetByIdAsync(groupId, ct);
        if (group is null) return ErrorKeys.GroupNotFound;
        if (group.IsSystem) return ErrorKeys.GroupCannotRenameSystem;

        name = (name ?? "").Trim();
        if (name.Length == 0) return ErrorKeys.GroupNameRequired;
        if (name.Length > 100) name = name[..100];

        await _groups.UpdateNameAsync(groupId, name, ct);
        return null;
    }

    /// <summary>Удалить группу. Системную группу удалить нельзя; обычную может удалить админ или создатель.</summary>
    public async Task<string?> DeleteAsync(long groupId, long requesterId, bool isAdmin, CancellationToken ct = default)
    {
        var group = await _groups.GetByIdAsync(groupId, ct);
        if (group is null) return ErrorKeys.GroupNotFound;
        if (group.IsSystem) return ErrorKeys.GroupCannotDeleteSystem;
        if (!isAdmin && group.CreatedBy != requesterId) return ErrorKeys.Forbidden;

        await _groups.DeleteAsync(groupId, ct);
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
            if (user is not null) result.Add(DtoMapper.ToDto(user));
        }
        return (result, null);
    }

    /// <summary>Добавить участника в группу (админ или участник группы).</summary>
    public async Task<string?> AddMemberAsync(long groupId, long userId, CancellationToken ct = default)
    {
        if (await _groups.GetByIdAsync(groupId, ct) is null) return ErrorKeys.GroupNotFound;
        if (await _users.GetByIdAsync(userId, ct) is null) return ErrorKeys.UserNotFound;
        var added = await _groups.AddMemberAsync(groupId, userId, TimeUtil.NowIso(), ct);
        if (added) await NotifySystemEventAsync(groupId, userId, SystemEvents.MemberAdded, ct);
        return null;
    }

    /// <summary>Исключить участника из группы. Из системной группы исключать нельзя.</summary>
    public async Task<string?> RemoveMemberAsync(long groupId, long userId, CancellationToken ct = default)
    {
        var group = await _groups.GetByIdAsync(groupId, ct);
        if (group is null) return ErrorKeys.GroupNotFound;
        if (group.IsSystem) return ErrorKeys.GroupCannotLeaveSystem;
        if (!await _groups.IsMemberAsync(groupId, userId, ct)) return ErrorKeys.NotGroupMember;

        await _groups.RemoveMemberAsync(groupId, userId, ct);
        await NotifySystemEventAsync(groupId, userId, SystemEvents.MemberRemoved, ct);
        return null;
    }
}
