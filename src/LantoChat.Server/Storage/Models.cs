namespace LantoChat.Server.Storage;

/// <summary>Строка таблицы users.</summary>
public sealed class UserRow
{
    public long Id { get; set; }
    public string Username { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string Role { get; set; } = "user";
    public string CreatedAt { get; set; } = "";
    public string? LastSeenAt { get; set; }
}

/// <summary>Строка таблицы groups.</summary>
public sealed class GroupRow
{
    public long Id { get; set; }
    public string? Name { get; set; }
    public string? SystemKey { get; set; }
    public bool IsSystem { get; set; }
    public long? CreatedBy { get; set; }
    public string CreatedAt { get; set; } = "";
}

/// <summary>Группа с агрегатами для списка групп пользователя.</summary>
public sealed class GroupListRow
{
    public long Id { get; set; }
    public string? Name { get; set; }
    public string? SystemKey { get; set; }
    public bool IsSystem { get; set; }
    public int MemberCount { get; set; }
    public int OnlineCount { get; set; }
    public string? LastMessageAt { get; set; }
}

/// <summary>Вспомогательные функции для работы со временем в UTC ISO-8601.</summary>
public static class TimeUtil
{
    /// <summary>Текущее время UTC в формате "yyyy-MM-ddTHH:mm:ss.fffZ".</summary>
    public static string NowIso() => DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");

    /// <summary>Привести DateTime к строке UTC ISO-8601.</summary>
    public static string ToIso(DateTime dt) => dt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
}
