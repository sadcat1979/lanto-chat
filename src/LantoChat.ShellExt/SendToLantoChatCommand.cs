using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace LantoChat.ShellExt;

/// <summary>
/// COM-класс «Отправить в LantoChat» для контекстного меню Windows 11
/// (modern-меню Проводника: IExplorerCommand + sparse-пакет).
/// CLSID должен совпадать с com:Class/desktop5:Verb в AppxManifest.xml.
/// </summary>
[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
[Guid("728E1810-8E08-48AF-A643-0819C61EF348")]
public sealed class SendToLantoChatCommand : IExplorerCommand
{
    /// <summary>S_OK.</summary>
    private const int S_OK = 0;

    /// <summary>E_NOTIMPL.</summary>
    private const int E_NOTIMPL = unchecked((int)0x80004001);

    /// <summary>Подпись пункта: локализованный MUIVerb из реестра (или ресурс).</summary>
    public int GetTitle(IShellItemArray? psiItemArray, out string? ppszName)
    {
        ppszName = ShellMenuInfo.Title;
        return S_OK;
    }

    /// <summary>Иконка пункта: путь к exe клиента из реестра.</summary>
    public int GetIcon(IShellItemArray? psiItemArray, out string? ppszIcon)
    {
        ppszIcon = ShellMenuInfo.Icon;
        return ppszIcon is null ? E_NOTIMPL : S_OK;
    }

    /// <summary>Подсказка не показывается.</summary>
    public int GetToolTip(IShellItemArray? psiItemArray, out string? ppszInfotip)
    {
        ppszInfotip = null;
        return E_NOTIMPL;
    }

    /// <summary>Канонический идентификатор: пустой GUID (в реестре не объявлен).</summary>
    public int GetCanonicalName(out Guid pguidCommandName)
    {
        pguidCommandName = Guid.Empty;
        return S_OK;
    }

    /// <summary>Команда всегда доступна.</summary>
    public int GetState(IShellItemArray? psiItemArray, bool fOkToBeSlow, out EXPCMDSTATE pCmdState)
    {
        pCmdState = EXPCMDSTATE.ECS_ENABLED;
        return S_OK;
    }

    /// <summary>
    /// Отправка выбранных файлов/папок в LantoChat: один запуск клиента с --send и всеми путями.
    /// Если клиент уже запущен, второй экземпляр передаст пути первому по pipe.
    /// </summary>
    public int Invoke(IShellItemArray? psiItemArray, IBindCtx? pbc)
    {
        try
        {
            var exe = ShellMenuInfo.ClientExe;
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return S_OK;

            var paths = CollectPaths(psiItemArray);
            if (paths.Count == 0)
            {
                // Выбор не передан — просто открыть приложение.
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
                return S_OK;
            }

            // Все пути в одном запуске: --send "путь1" "путь2" … — клиент покажет один диалог выбора получателя.
            var args = new System.Text.StringBuilder("--send");
            foreach (var path in paths)
                args.Append(" \"").Append(path).Append('"');
            Process.Start(new ProcessStartInfo(exe, args.ToString()) { UseShellExecute = true });
        }
        catch
        {
            // Сбой запуска не должен ронять Explorer — команда завершается без UI.
        }

        return S_OK;
    }

    /// <summary>Флаги без подменю (пункт верхнего уровня modern-меню).</summary>
    public int GetFlags(out EXPCMDFLAGS pFlags)
    {
        pFlags = EXPCMDFLAGS.ECF_DEFAULT;
        return S_OK;
    }

    /// <summary>Подкоманды не поддерживаются (ограничение modern-меню: один уровень).</summary>
    public int EnumSubCommands(out IEnumExplorerCommand? ppEnum)
    {
        ppEnum = null;
        return E_NOTIMPL;
    }

    /// <summary>Собрать пути выбранных файлов/папок.</summary>
    private static List<string> CollectPaths(IShellItemArray? items)
    {
        var paths = new List<string>();
        if (items is null) return paths;

        try
        {
            if (items.GetCount(out var count) != S_OK || count == 0) return paths;
            for (uint i = 0; i < count; i++)
            {
                if (items.GetItemAt(i, out var item) != S_OK || item is null) continue;
                var path = GetFileSystemPath(item);
                if (!string.IsNullOrEmpty(path)) paths.Add(path);
            }
        }
        catch
        {
            // Неполный массив элементов — вернём то, что успели собрать.
        }

        return paths;
    }

    /// <summary>Путь к элементу оболочки (файловая система); для виртуальных — без обработки.</summary>
    private static string? GetFileSystemPath(IShellItem item)
    {
        if (item.GetDisplayName(SIGDN.SIGDN_FILESYSPATH, out var path) == S_OK && !string.IsNullOrEmpty(path))
            return path;
        if (item.GetDisplayName(SIGDN.SIGDN_DESKTOPABSOLUTEPARSING, out path) == S_OK && !string.IsNullOrEmpty(path))
            return path;
        return null;
    }
}
