using System.Reflection;
using System.Runtime.InteropServices;
using LantoChat.Shared;

namespace LantoChat.Client.Services;

/// <summary>Сведения о машине и клиенте для handshake hello (сессия на сервере).</summary>
public static class MachineInfoProvider
{
    /// <summary>Имя компьютера.</summary>
    public static string ComputerName => Environment.MachineName;

    /// <summary>Версия ОС (например, "Microsoft Windows 10.0.22631").</summary>
    public static string OsVersion => RuntimeInformation.OSDescription;

    /// <summary>Версия клиента "x.y.z" из свойств сборки.</summary>
    public static string ClientVersion
    {
        get
        {
            var version = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);
            return $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
        }
    }

    /// <summary>Текущий язык интерфейса ("ru"/"en").</summary>
    public static string Locale => LocalizationService.Instance.CurrentLanguage;

    /// <summary>Сформировать hello-сообщение для сервера.</summary>
    public static HelloRequest CreateHello() => new()
    {
        ComputerName = ComputerName,
        OsVersion = OsVersion,
        ClientVersion = ClientVersion,
        Locale = Locale
    };
}
