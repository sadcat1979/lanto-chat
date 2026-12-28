using LantoChat.Server.Storage;
using LantoChat.Shared;

namespace LantoChat.Server.Services;

/// <summary>Преобразование строк БД в DTO API.</summary>
public static class DtoMapper
{
    /// <summary>Пользователь БД → UserDto. Presence подставляется вызывающим кодом (по умолчанию offline).</summary>
    public static UserDto ToDto(UserRow row, string presence = "offline", int activeSessions = 0,
        bool isDefaultPassword = false) => new()
    {
        Id = row.Id,
        Username = row.Username,
        DisplayName = row.DisplayName,
        Role = row.Role,
        IsDefaultPassword = isDefaultPassword,
        MobilePhone = row.MobilePhone,
        WorkPhone = row.WorkPhone,
        AvatarEmoji = row.AvatarEmoji,
        HasAvatarPhoto = !string.IsNullOrEmpty(row.AvatarUpdatedAt),
        AvatarUpdatedAt = row.AvatarUpdatedAt,
        Presence = presence,
        LastSeenAt = row.LastSeenAt,
        ActiveSessions = activeSessions
    };

    /// <summary>Группа БД → GroupDto.</summary>
    public static GroupDto ToDto(GroupRow row, int memberCount = 0) => new()
    {
        Id = row.Id,
        Name = row.IsSystem ? null : row.Name,
        SystemKey = row.SystemKey,
        IsSystem = row.IsSystem,
        IsPrivate = row.IsPrivate,
        MemberCount = memberCount
    };

    /// <summary>Вложение БД → AttachmentDto.</summary>
    public static AttachmentDto ToDto(AttachmentRow row) => new()
    {
        Id = row.Id,
        FileName = row.FileName,
        Size = row.Size,
        Sha256 = row.Sha256,
        IsDirectory = row.IsDirectory
    };

    /// <summary>Группа из агрегированного списка → GroupDto.</summary>
    public static GroupDto ToDto(GroupListRow row) => new()
    {
        Id = row.Id,
        Name = row.IsSystem ? null : row.Name,
        SystemKey = row.SystemKey,
        IsSystem = row.IsSystem,
        IsPrivate = row.IsPrivate,
        MemberCount = row.MemberCount,
        OnlineCount = row.OnlineCount,
        LastMessageAt = row.LastMessageAt,
        UnreadCount = 0
    };
}
