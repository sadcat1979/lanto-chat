using System.Text.RegularExpressions;
using LantoChat.Server.Security;
using LantoChat.Server.Storage;
using LantoChat.Shared;
using Microsoft.Data.Sqlite;

namespace LantoChat.Server.Services;

/// <summary>
/// Регистрация, вход и пароли. На пустой базе создаётся администратор LanChatAdmin
/// с временным паролем по умолчанию; самостоятельная регистрация по умолчанию закрыта.
/// Каждый новый пользователь автоматически вступает в системную группу "general".
/// </summary>
public sealed partial class AuthService
{
    /// <summary>Ключ настройки самостоятельной регистрации в таблице server_settings.</summary>
    public const string RegistrationEnabledSettingKey = "registration_enabled";

    private readonly UserRepository _users;
    private readonly GroupService _groups;
    private readonly TokenService _tokens;
    private readonly PasswordHasher _hasher;
    private readonly ServerSettingsRepository _settings;
    private readonly ILogger<AuthService> _logger;

    /// <summary>Сериализует регистрации и первичное создание администратора.</summary>
    private static readonly SemaphoreSlim RegistrationGate = new(1, 1);

    public AuthService(UserRepository users, GroupService groups, TokenService tokens, PasswordHasher hasher,
        ServerSettingsRepository settings, ILogger<AuthService> logger)
    {
        _users = users;
        _groups = groups;
        _tokens = tokens;
        _hasher = hasher;
        _settings = settings;
        _logger = logger;
    }

    /// <summary>Проверка логина: 3–32 символа, латиница, цифры, точка, дефис, подчёркивание.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9_.-]{3,32}$")]
    public static partial Regex UsernameRegex();

    /// <summary>
    /// Открыта ли самостоятельная регистрация.
    /// По умолчанию закрыта; включает её только администратор в админ-консоли
    /// (server_settings.registration_enabled = true).
    /// </summary>
    public async Task<bool> IsRegistrationEnabledAsync(CancellationToken ct = default)
    {
        var raw = await _settings.GetAsync(RegistrationEnabledSettingKey, ct).ConfigureAwait(false);
        return bool.TryParse(raw, out var explicitValue) && explicitValue;
    }

    /// <summary>Записать переключатель самостоятельной регистрации (админ-панель).</summary>
    public Task SetRegistrationEnabledAsync(bool enabled, CancellationToken ct = default) =>
        _settings.SetAsync(RegistrationEnabledSettingKey, enabled ? "true" : "false", ct);

    /// <summary>
    /// Создать первого администратора на пустой базе. Если пользователи уже есть,
    /// ничего не делает. Пароль по умолчанию — временный (клиент просит сменить его
    /// при первом входе в админ-консоль).
    /// </summary>
    public async Task EnsureDefaultAdminAsync(CancellationToken ct = default)
    {
        await RegistrationGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (await _users.CountAsync(ct).ConfigureAwait(false) > 0) return;

            var hash = _hasher.Hash(DefaultAdminCredentials.Password);
            long userId;
            try
            {
                userId = await _users.CreateAsync(DefaultAdminCredentials.Username,
                    DefaultAdminCredentials.Username, hash, "admin", TimeUtil.NowIso(), ct).ConfigureAwait(false);
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
            {
                // Администратора уже создал параллельный запуск.
                return;
            }

            await _groups.AddUserToSystemGroupAsync(userId, ct).ConfigureAwait(false);
            await _settings.SetAsync(RegistrationEnabledSettingKey, "false", ct).ConfigureAwait(false);
            _logger.LogWarning(
                "На пустой базе создан администратор {Username} с паролем по умолчанию. Смените пароль при входе в админ-консоль.",
                DefaultAdminCredentials.Username);
        }
        finally
        {
            RegistrationGate.Release();
        }
    }

    /// <summary>Совпадает ли пароль пользователя с временным паролем администратора по умолчанию.</summary>
    public bool IsDefaultPassword(UserRow user) =>
        _hasher.Verify(DefaultAdminCredentials.Password, user.PasswordHash);

    /// <summary>Зарегистрировать пользователя. Возвращает токен и DTO либо ключ ошибки.</summary>
    public async Task<(AuthResponse? Response, string? Error)> RegisterAsync(RegisterRequest request, CancellationToken ct = default)
    {
        // Иначе два одновременных первых запроса оба увидят COUNT(*)=0 и получат роль admin.
        await RegistrationGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await RegisterCoreAsync(request, ct).ConfigureAwait(false);
        }
        finally
        {
            RegistrationGate.Release();
        }
    }

    private async Task<(AuthResponse? Response, string? Error)> RegisterCoreAsync(RegisterRequest request, CancellationToken ct)
    {
        // Саморегистрация закрыта, пока администратор не включит её в админ-консоли.
        if (!await IsRegistrationEnabledAsync(ct).ConfigureAwait(false))
            return (null, ErrorKeys.RegistrationDisabled);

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

        // Самостоятельная регистрация всегда создаёт обычного пользователя;
        // администраторов назначает только действующий администратор.
        const string role = "user";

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

        return (new AuthResponse { Token = token, User = DtoMapper.ToDto(user!, isDefaultPassword: IsDefaultPassword(user!)) }, null);
    }

    /// <summary>Войти по логину и паролю.</summary>
    public async Task<(AuthResponse? Response, string? Error)> LoginAsync(LoginRequest request, CancellationToken ct = default)
    {
        var username = (request.Username ?? "").Trim();
        var password = request.Password ?? "";

        var user = await _users.GetByUsernameAsync(username, ct);
        // Для входа возвращаем конкретную причину: пользователь не найден или неверный пароль.
        if (user is null) return (null, ErrorKeys.UserNotFound);
        if (!_hasher.Verify(password, user.PasswordHash)) return (null, ErrorKeys.InvalidPassword);

        var token = await _tokens.IssueAsync(user.Id, ct);
        _logger.LogInformation("Вход пользователя {Username} (id={UserId})", user.Username, user.Id);
        return (new AuthResponse { Token = token, User = DtoMapper.ToDto(user, isDefaultPassword: IsDefaultPassword(user)) }, null);
    }

    /// <summary>
    /// Сменить собственный пароль, подтвердив текущий. Пароль по умолчанию нельзя
    /// оставить или выбрать новым. Возвращает обновлённую строку пользователя либо ключ ошибки.
    /// </summary>
    public async Task<(UserRow? User, string? Error)> ChangePasswordAsync(
        long userId, string? currentPassword, string? newPassword, CancellationToken ct = default)
    {
        var user = await _users.GetByIdAsync(userId, ct).ConfigureAwait(false);
        if (user is null) return (null, ErrorKeys.UserNotFound);
        if (!_hasher.Verify(currentPassword ?? "", user.PasswordHash)) return (null, ErrorKeys.InvalidPassword);

        newPassword ??= "";
        if (newPassword.Length < 6) return (null, ErrorKeys.PasswordTooShort);
        if (_hasher.Verify(newPassword, user.PasswordHash)) return (null, ErrorKeys.PasswordSame);
        if (string.Equals(newPassword, DefaultAdminCredentials.Password, StringComparison.Ordinal))
            return (null, ErrorKeys.PasswordDefaultForbidden);

        await _users.UpdateAsync(userId, null, null, null, _hasher.Hash(newPassword), ct).ConfigureAwait(false);
        _logger.LogInformation("Пользователь {Username} (id={UserId}) сменил пароль", user.Username, user.Id);
        return (await _users.GetByIdAsync(userId, ct).ConfigureAwait(false), null);
    }

    /// <summary>Выйти из системы (отозвать токен).</summary>
    public Task LogoutAsync(string? token, CancellationToken ct = default) =>
        string.IsNullOrWhiteSpace(token) ? Task.CompletedTask : _tokens.RevokeAsync(token, ct);

    /// <summary>Получить пользователя по токену.</summary>
    public Task<UserRow?> GetByTokenAsync(string token, CancellationToken ct = default) => _tokens.ValidateAsync(token, ct);
}
