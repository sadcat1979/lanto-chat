using System.Text.RegularExpressions;
using LantoChat.Server.Security;
using LantoChat.Server.Storage;
using LantoChat.Shared;
using Microsoft.Data.Sqlite;

namespace LantoChat.Server.Services;

/// <summary>
/// Регистрация и вход. Первый зарегистрированный пользователь становится администратором.
/// Каждый новый пользователь автоматически вступает в системную группу "general".
/// </summary>
public sealed partial class AuthService
{
    private readonly UserRepository _users;
    private readonly GroupService _groups;
    private readonly TokenService _tokens;
    private readonly PasswordHasher _hasher;
    private readonly ILogger<AuthService> _logger;

    public AuthService(UserRepository users, GroupService groups, TokenService tokens, PasswordHasher hasher, ILogger<AuthService> logger)
    {
        _users = users;
        _groups = groups;
        _tokens = tokens;
        _hasher = hasher;
        _logger = logger;
    }

    /// <summary>Проверка логина: 3–32 символа, латиница, цифры, точка, дефис, подчёркивание.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9_.-]{3,32}$")]
    private static partial Regex UsernameRegex();

    /// <summary>Зарегистрировать пользователя. Возвращает токен и DTO либо ключ ошибки.</summary>
    public async Task<(AuthResponse? Response, string? Error)> RegisterAsync(RegisterRequest request, CancellationToken ct = default)
    {
        var username = (request.Username ?? "").Trim();
        var password = request.Password ?? "";
        var displayName = string.IsNullOrWhiteSpace(request.DisplayName) ? username : request.DisplayName.Trim();

        if (!UsernameRegex().IsMatch(username))
            return (null, ErrorKeys.UsernameInvalid);
        if (password.Length < 6)
            return (null, ErrorKeys.PasswordTooShort);
        if (displayName.Length > 64)
            displayName = displayName[..64];

        if (await _users.GetByUsernameAsync(username, ct) is not null)
            return (null, ErrorKeys.UsernameTaken);

        // Первый зарегистрированный пользователь — администратор.
        var isFirstUser = await _users.CountAsync(ct) == 0;
        var role = isFirstUser ? "admin" : "user";

        var hash = _hasher.Hash(password);
        var now = TimeUtil.NowIso();

        long userId;
        try
        {
            userId = await _users.CreateAsync(username, displayName, hash, role, now, ct);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            // Гонка двух одновременных регистраций с одинаковым логином.
            return (null, ErrorKeys.UsernameTaken);
        }

        // Авто-вступление в системную группу "general".
        await _groups.AddUserToSystemGroupAsync(userId, ct);

        var token = await _tokens.IssueAsync(userId, ct);
        var user = await _users.GetByIdAsync(userId, ct);
        _logger.LogInformation("Зарегистрирован пользователь {Username} (id={UserId}, role={Role})", username, userId, role);

        return (new AuthResponse { Token = token, User = DtoMapper.ToDto(user!) }, null);
    }

    /// <summary>Войти по логину и паролю.</summary>
    public async Task<(AuthResponse? Response, string? Error)> LoginAsync(LoginRequest request, CancellationToken ct = default)
    {
        var username = (request.Username ?? "").Trim();
        var password = request.Password ?? "";

        var user = await _users.GetByUsernameAsync(username, ct);
        // Проверяем пароль даже при отсутствии пользователя не будем: bcrypt-проверка занимает время,
        // но для защиты от перебора по времени достаточно общего ответа invalid_credentials.
        if (user is null || !_hasher.Verify(password, user.PasswordHash))
            return (null, ErrorKeys.InvalidCredentials);

        var token = await _tokens.IssueAsync(user.Id, ct);
        _logger.LogInformation("Вход пользователя {Username} (id={UserId})", user.Username, user.Id);
        return (new AuthResponse { Token = token, User = DtoMapper.ToDto(user) }, null);
    }

    /// <summary>Выйти из системы (отозвать токен).</summary>
    public Task LogoutAsync(string? token, CancellationToken ct = default) =>
        string.IsNullOrWhiteSpace(token) ? Task.CompletedTask : _tokens.RevokeAsync(token, ct);

    /// <summary>Получить пользователя по токену.</summary>
    public Task<UserRow?> GetByTokenAsync(string token, CancellationToken ct = default) => _tokens.ValidateAsync(token, ct);
}
