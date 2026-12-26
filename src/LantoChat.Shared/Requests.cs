namespace LantoChat.Shared;

/// <summary>Запрос регистрации нового пользователя.</summary>
public sealed class RegisterRequest
{
    public string Username { get; set; } = "";
    public string? DisplayName { get; set; }
    public string Password { get; set; } = "";
}

/// <summary>Запрос входа.</summary>
public sealed class LoginRequest
{
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
}

/// <summary>Ответ на успешную регистрацию/вход: токен и данные пользователя.</summary>
public sealed class AuthResponse
{
    public string Token { get; set; } = "";
    public UserDto User { get; set; } = new();
}

/// <summary>Запрос создания группы.</summary>
public sealed class CreateGroupRequest
{
    public string Name { get; set; } = "";
}

/// <summary>Запрос переименования группы.</summary>
public sealed class RenameGroupRequest
{
    public string Name { get; set; } = "";
}

/// <summary>Запрос добавления участника в группу.</summary>
public sealed class AddMemberRequest
{
    public long UserId { get; set; }
}
