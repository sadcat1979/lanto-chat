using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace LantoChat.Client.Services;

/// <summary>
/// Пункт контекстного меню Explorer «Отправить в LantoChat» / «Send to LantoChat».
/// Классическая часть регистрируется в HKCU (без прав администратора) для файлов (*) и папок (directory);
/// современная часть (Windows 11) — sparse-пакет LantoChatShellMenu с COM-сервером IExplorerCommand.
/// Подпись (MUIVerb) перезаписывается при смене языка, command — при каждом запуске,
/// чтобы путь к exe оставался актуальным.
/// </summary>
public static class ShellContextMenu
{
    /// <summary>Имя канонического ключа классического пункта меню.</summary>
    public const string VerbKeyName = "LantoChatSend";

    /// <summary>Имя sparse-пакета для modern-меню Windows 11.</summary>
    public const string PackageName = "LantoChatShellMenu";

    /// <summary>Файл пакета, лежащий рядом с exe клиента (ставится инсталлятором).</summary>
    public const string PackageFileName = "LantoChat.Shell.msix";

    /// <summary>Ключи реестра: класс «все файлы» и класс «папки».</summary>
    private static readonly string[] KeyPaths =
    {
        @"Software\Classes\*\shell\LantoChatSend",
        @"Software\Classes\directory\shell\LantoChatSend",
    };

    /// <summary>
    /// Корни, где могли остаться пункты от предыдущих версий:
    /// классические пункты и обработчики меню (shellex).
    /// </summary>
    private static readonly string[] LegacyRoots =
    {
        @"Software\Classes\*\shell",
        @"Software\Classes\directory\shell",
        @"Software\Classes\AllFilesystemObjects\shell",
        @"Software\Classes\Folder\shell",
        @"Software\Classes\Drive\shell",
        @"Software\Classes\*\shellex\ContextMenuHandlers",
        @"Software\Classes\directory\shellex\ContextMenuHandlers",
        @"Software\Classes\AllFilesystemObjects\shellex\ContextMenuHandlers",
    };

    /// <summary>
    /// Создать/обновить пункт меню: подпись, иконка и команда запуска с --send "%1".
    /// hiddenFromClassic добавляет LegacyDisable: ключ остаётся источником данных для modern-меню
    /// Windows 11, но не показывается вторым пунктом в классическом/дополнительном меню.
    /// </summary>
    public static void Register(string exePath, string verb, bool hiddenFromClassic = false)
    {
        if (string.IsNullOrWhiteSpace(exePath) || string.IsNullOrWhiteSpace(verb)) return;

        foreach (var keyPath in KeyPaths)
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(keyPath);
                if (key is null) continue;
                key.SetValue("MUIVerb", verb);
                key.SetValue("Icon", "\"" + exePath + "\"");
                if (hiddenFromClassic) key.SetValue("LegacyDisable", "");
                else key.DeleteValue("LegacyDisable", throwOnMissingValue: false);
                using var command = key.CreateSubKey("command");
                command?.SetValue("", "\"" + exePath + "\" --send \"%1\"");
            }
            catch
            {
                // Нет доступа к реестру — пункт меню просто не обновится.
            }
        }
    }

    /// <summary>Удалить классический пункт контекстного меню (файлы и папки).</summary>
    public static void Unregister()
    {
        foreach (var keyPath in KeyPaths)
        {
            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(keyPath, throwOnMissingSubKey: false);
            }
            catch
            {
                // Ключ уже удалён или недоступен — не критично.
            }
        }
    }

    /// <summary>Есть ли классический пункт меню в реестре текущего пользователя.</summary>
    public static bool IsRegistered()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyPaths[0]);
            return key is not null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Удалить пункты, оставшиеся от предыдущих версий: любые ключи с префиксом LantoChat
    /// в ветках контекстного меню, кроме канонического LantoChatSend (и его обработчиков).
    /// Возвращает число удалённых ключей.
    /// </summary>
    public static int CleanupLegacy(bool includeCanonical = false)
    {
        var removed = 0;
        foreach (var rootPath in LegacyRoots)
        {
            try
            {
                using var root = Registry.CurrentUser.OpenSubKey(rootPath, writable: true);
                if (root is null) continue;

                foreach (var name in root.GetSubKeyNames())
                {
                    if (!LooksLikeLantoChatVerb(root, name)) continue;
                    // Канонический классический пункт — не мусор.
                    var isCanonical = string.Equals(name, VerbKeyName, StringComparison.OrdinalIgnoreCase)
                        && !rootPath.EndsWith("ContextMenuHandlers", StringComparison.OrdinalIgnoreCase);
                    if (isCanonical && !includeCanonical) continue;

                    try
                    {
                        root.DeleteSubKeyTree(name, throwOnMissingSubKey: false);
                        removed++;
                    }
                    catch
                    {
                        // Ключ занят или недоступен — пропускаем.
                    }
                }
            }
            catch
            {
                // Ветка недоступна — пропускаем.
            }
        }
        return removed;
    }

    /// <summary>Ключ меню относится к LantoChat по имени или по подписи/команде.</summary>
    private static bool LooksLikeLantoChatVerb(RegistryKey parent, string name)
    {
        if (name.StartsWith("LantoChat", StringComparison.OrdinalIgnoreCase)) return true;
        try
        {
            using var key = parent.OpenSubKey(name);
            if (key is null) return false;
            foreach (var valueName in new[] { "", "MUIVerb", "Icon" })
                if (key.GetValue(valueName) is string text
                    && text.Contains("LantoChat", StringComparison.OrdinalIgnoreCase))
                    return true;
            using var command = key.OpenSubKey("command");
            return command?.GetValue("") is string cmd
                && cmd.Contains("LantoChat", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Применить пункт меню для текущей ОС: Windows 11 — modern-пакет (классический ключ
    /// скрыт через LegacyDisable и служит только метаданными), Windows 10 — классический пункт.
    /// При отключении / недоступности modern-части все старые пункты LantoChat удаляются.
    /// </summary>
    public static async Task ApplyAsync(string exePath, bool enabled, string verb)
    {
        if (!enabled)
        {
            Unregister();
            CleanupLegacy(includeCanonical: true);
            await SyncModernAsync(exePath, false).ConfigureAwait(false);
            return;
        }

        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            Register(exePath, verb, hiddenFromClassic: true);
            CleanupLegacy();
            var modernInstalled = await IsModernInstalledAsync().ConfigureAwait(false);
            if (!modernInstalled)
                modernInstalled = await InstallModernAsync(exePath).ConfigureAwait(false);
            if (!modernInstalled)
                Register(exePath, verb, hiddenFromClassic: false); // fallback: обычный пункт Win10-стиля
        }
        else
        {
            Register(exePath, verb, hiddenFromClassic: false);
            CleanupLegacy();
            await SyncModernAsync(exePath, false).ConfigureAwait(false);
        }
    }

    /// <summary>Путь к файлу sparse-пакета рядом с exe клиента (null — файла нет).</summary>
    public static string? FindPackageFile(string exePath)
    {
        try
        {
            var dir = Path.GetDirectoryName(exePath);
            if (string.IsNullOrEmpty(dir)) return null;
            var path = Path.Combine(dir, PackageFileName);
            return File.Exists(path) ? path : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Установлен ли sparse-пакет modern-меню для текущего пользователя.</summary>
    public static async Task<bool> IsModernInstalledAsync()
    {
        var output = await RunPowerShellAsync(
            "if (Get-AppxPackage -Name '" + PackageName + "') { 'yes' } else { 'no' }").ConfigureAwait(false);
        return output.Contains("yes", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Установить/восстановить sparse-пакет modern-меню из файла рядом с exe клиента.
    /// false — файла пакета нет или установка не удалась (например, нет доверия сертификату).
    /// </summary>
    public static async Task<bool> InstallModernAsync(string exePath)
    {
        var pkg = FindPackageFile(exePath);
        if (pkg is null) return false;
        var dir = Path.GetDirectoryName(exePath) ?? "";
        var command =
            "$ErrorActionPreference='Stop'; " +
            "Get-AppxPackage -Name '" + PackageName + "' | Remove-AppxPackage -ErrorAction SilentlyContinue; " +
            "Add-AppxPackage -Path '" + pkg.Replace("'", "''") + "' -ExternalLocation '" + dir.Replace("'", "''") + "'";
        var output = await RunPowerShellAsync(command).ConfigureAwait(false);
        return !output.Contains("error", StringComparison.OrdinalIgnoreCase)
            && await IsModernInstalledAsync().ConfigureAwait(false);
    }

    /// <summary>Удалить sparse-пакет modern-меню (пункт исчезнет и из меню Windows 11).</summary>
    public static async Task UninstallModernAsync()
    {
        await RunPowerShellAsync(
            "Get-AppxPackage -Name '" + PackageName + "' | Remove-AppxPackage -ErrorAction SilentlyContinue")
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Привести modern-часть в соответствие с настройкой: включено — убедиться, что пакет установлен
    /// (если есть файл пакета); выключено — удалить пакет.
    /// </summary>
    public static async Task SyncModernAsync(string exePath, bool enabled)
    {
        try
        {
            var installed = await IsModernInstalledAsync().ConfigureAwait(false);
            if (enabled)
            {
                if (!installed) await InstallModernAsync(exePath).ConfigureAwait(false);
            }
            else if (installed)
            {
                await UninstallModernAsync().ConfigureAwait(false);
            }
        }
        catch
        {
            // Modern-часть не критична для работы клиента — ошибка не должна всплывать наружу.
        }
    }

    /// <summary>Выполнить команду PowerShell без окна и вернуть её вывод.</summary>
    private static async Task<string> RunPowerShellAsync(string command)
    {
        try
        {
            var psi = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" + command.Replace("\"", "\\\"") + "\"",
            };
            using var process = Process.Start(psi);
            if (process is null) return "";
            var output = await process.StandardOutput.ReadToEndAsync().ConfigureAwait(false);
            var error = await process.StandardError.ReadToEndAsync().ConfigureAwait(false);
            await process.WaitForExitAsync().ConfigureAwait(false);
            return output + error;
        }
        catch
        {
            return "";
        }
    }
}
