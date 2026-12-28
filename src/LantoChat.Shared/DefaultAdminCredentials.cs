namespace LantoChat.Shared;

/// <summary>
/// Учётная запись администратора, которая создаётся на пустом сервере.
/// Пароль по умолчанию считается временным: при входе в админ-консоль клиент
/// просит его сменить.
/// </summary>
public static class DefaultAdminCredentials
{
    public const string Username = "LanChatAdmin";
    public const string Password = "LCADefPass!";
}
