using Microsoft.Win32;

namespace LantoChat.Client.Services;

/// <summary>
/// Автозапуск клиента вместе с Windows: запись в HKCU\...\Run.
/// Значение по умолчанию настройки AutoStart = true, поэтому при первом запуске
/// приложение само регистрирует себя в автозагрузке; выключение удаляет ключ.
/// </summary>
public static class AutoStartService
{
    /// <summary>Ключ реестра HKCU\Software\Microsoft\Windows\CurrentVersion\Run.</summary>
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>Имя значения в ключе автозагрузки.</summary>
    private const string ValueName = "LantoChat";

    /// <summary>Применить состояние автозапуска: записать или удалить ключ реестра.</summary>
    public static void Apply(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key is null) return;

            if (enabled)
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe)) return;
                key.SetValue(ValueName, "\"" + exe + "\"");
            }
            else if (key.GetValue(ValueName) is not null)
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }
        catch
        {
            // Нет доступа к реестру — автозапуск применится при следующем запуске.
        }
    }
}
