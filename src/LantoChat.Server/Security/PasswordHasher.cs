using LantoChat.Server.Models;

namespace LantoChat.Server.Security;

/// <summary>Хеширование и проверка паролей (bcrypt).</summary>
public sealed class PasswordHasher
{
    private readonly int _workFactor;

    public PasswordHasher(AuthSection config)
    {
        _workFactor = Math.Clamp(config.BcryptWorkFactor, 4, 16);
    }

    /// <summary>Получить bcrypt-хеш пароля.</summary>
    public string Hash(string password) => BCrypt.Net.BCrypt.HashPassword(password, workFactor: _workFactor);

    /// <summary>Проверить пароль против сохранённого хеша. Повреждённый хеш считается несовпадением.</summary>
    public bool Verify(string password, string hash)
    {
        try
        {
            return BCrypt.Net.BCrypt.Verify(password, hash);
        }
        catch
        {
            return false;
        }
    }
}
