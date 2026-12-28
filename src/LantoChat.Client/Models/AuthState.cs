namespace LantoChat.Client.Models;

/// <summary>Сохранённое состояние входа (%APPDATA%\LantoChat\auth.json).</summary>
public sealed class AuthState
{
    /// <summary>Адрес сервера, например http://192.168.1.10:7800.</summary>
    public string ServerUrl { get; set; } = "";

    /// <summary>Токен доступа (Bearer).</summary>
    public string Token { get; set; } = "";

    public long UserId { get; set; }
    public string Username { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Role { get; set; } = "user";
    /// <summary>У администратора всё ещё установлен пароль по умолчанию.</summary>
    public bool IsDefaultPassword { get; set; }
}
