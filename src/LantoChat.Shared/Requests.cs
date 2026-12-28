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

/// <summary>Смена собственного пароля (текущий пароль обязателен).</summary>
public sealed class ChangePasswordRequest
{
    public string CurrentPassword { get; set; } = "";
    public string NewPassword { get; set; } = "";
    /// <summary>Идентификатор текущей WS-сессии, которую не нужно завершать при смене пароля.</summary>
    public string? SessionId { get; set; }
}

/// <summary>Изменение собственного логина и отображаемого имени.</summary>
public sealed class UpdateProfileRequest
{
    public string Username { get; set; } = "";
    public string DisplayName { get; set; } = "";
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

/// <summary>Статус самостоятельной регистрации (для формы входа).</summary>
public sealed class RegistrationStatusResponse
{
    public bool Enabled { get; set; }
}

/// <summary>Переключатель самостоятельной регистрации в админ-панели.</summary>
public sealed class RegistrationSettingRequest
{
    public bool Enabled { get; set; }
}

/// <summary>Создание пользователя администратором.</summary>
public sealed class AdminCreateUserRequest
{
    public string Username { get; set; } = "";
    public string? DisplayName { get; set; }
    public string Password { get; set; } = "";
    /// <summary>"admin" или "user".</summary>
    public string? Role { get; set; }
}

/// <summary>Изменение данных пользователя администратором (null/пусто — не менять).</summary>
public sealed class AdminUpdateUserRequest
{
    public string? Username { get; set; }
    public string? DisplayName { get; set; }
    /// <summary>Новый пароль; пусто — оставить прежний.</summary>
    public string? Password { get; set; }
    /// <summary>"admin" или "user".</summary>
    public string? Role { get; set; }
}

/// <summary>Срок хранения серверных данных в днях (0 — данные не удаляются).</summary>
public sealed class ServerCleanupRetentionRequest
{
    public int RetentionDays { get; set; }
}

/// <summary>Редактирование собственного текстового сообщения (PUT /api/groups/{groupId}/messages/{messageId}).</summary>
public sealed class EditMessageRequest
{
    public string Text { get; set; } = "";
}
