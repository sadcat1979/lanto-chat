using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace LantoChat.ShellExt;

// COM-интерфейсы оболочки для пункта контекстного меню Windows 11.
// Порядок членов соответствует ShObjIdl_core.idl Windows SDK (порядок vtable).

/// <summary>Состояние команды оболочки (EXPCMDSTATE).</summary>
public enum EXPCMDSTATE
{
    /// <summary>Команда доступна.</summary>
    ECS_ENABLED = 0,
    /// <summary>Команда недоступна.</summary>
    ECS_DISABLED = 1,
    /// <summary>Команда скрыта.</summary>
    ECS_HIDDEN = 2,
}

/// <summary>Флаги команды оболочки (EXPCMDFLAGS).</summary>
[Flags]
public enum EXPCMDFLAGS
{
    /// <summary>Особых флагов нет.</summary>
    ECF_DEFAULT = 0,
}

/// <summary>Способы запроса отображаемого имени элемента (SIGDN).</summary>
public enum SIGDN : uint
{
    /// <summary>Обычное отображаемое имя.</summary>
    SIGDN_NORMALDISPLAY = 0,
    /// <summary>Абсолютный путь с учётом расширения (рабочий стол).</summary>
    SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000,
    /// <summary>Абсолютный путь к файлу в файловой системе.</summary>
    SIGDN_FILESYSPATH = 0x80058000,
}

/// <summary>
/// IExplorerCommand (ShObjIdl_core.h): команда контекстного меню нового
/// поколения Windows 11. Заголовок, иконка, состояние и вызов.
/// </summary>
[ComImport]
[Guid("a08ce4d0-fa25-44ab-b57c-c7b1c323e0b9")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IExplorerCommand
{
    /// <summary>Текст пункта меню.</summary>
    [PreserveSig]
    int GetTitle(IShellItemArray? psiItemArray, [MarshalAs(UnmanagedType.LPWStr)] out string? ppszName);

    /// <summary>Строка иконки ("путь" или "путь,-индекс").</summary>
    [PreserveSig]
    int GetIcon(IShellItemArray? psiItemArray, [MarshalAs(UnmanagedType.LPWStr)] out string? ppszIcon);

    /// <summary>Подсказка (не используется).</summary>
    [PreserveSig]
    int GetToolTip(IShellItemArray? psiItemArray, [MarshalAs(UnmanagedType.LPWStr)] out string? ppszInfotip);

    /// <summary>Канонический идентификатор команды.</summary>
    [PreserveSig]
    int GetCanonicalName(out Guid pguidCommandName);

    /// <summary>Состояние команды (доступна/скрыта).</summary>
    [PreserveSig]
    int GetState(IShellItemArray? psiItemArray, [MarshalAs(UnmanagedType.Bool)] bool fOkToBeSlow, out EXPCMDSTATE pCmdState);

    /// <summary>Вызов команды пользователем.</summary>
    [PreserveSig]
    int Invoke(IShellItemArray? psiItemArray, IBindCtx? pbc);

    /// <summary>Флаги команды.</summary>
    [PreserveSig]
    int GetFlags(out EXPCMDFLAGS pFlags);

    /// <summary>Перечисление подкоманд (не реализуется: подменю не используются).</summary>
    [PreserveSig]
    int EnumSubCommands(out IEnumExplorerCommand? ppEnum);
}

/// <summary>Перечислитель подкоманд IExplorerCommand (не используется).</summary>
[ComImport]
[Guid("a88826f8-186f-4987-aade-ea0cef8fbfe8")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IEnumExplorerCommand
{
}

/// <summary>
/// IShellItemArray: массив выбранных элементов оболочки.
/// Порядок членов соответствует ShObjIdl_core.idl.
/// </summary>
[ComImport]
[Guid("b63ea76d-1f85-456f-a19c-48159efa858b")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IShellItemArray
{
    /// <summary>Привязка обработчика (не используется).</summary>
    [PreserveSig]
    int BindToHandler(IBindCtx? pbc, [In] ref Guid bhid, [In] ref Guid riid, out IntPtr ppvOut);

    /// <summary>Хранилище свойств (не используется).</summary>
    [PreserveSig]
    int GetPropertyStore(int flags, [In] ref Guid riid, out IntPtr ppv);

    /// <summary>Описания свойств (не используется).</summary>
    [PreserveSig]
    int GetPropertyDescriptionList([In] ref Guid keyType, [In] ref Guid riid, out IntPtr ppv);

    /// <summary>Атрибуты элементов (не используется).</summary>
    [PreserveSig]
    int GetAttributes(int attribFlags, ulong sfgaoMask, out ulong psfgaoAttribs);

    /// <summary>Количество выбранных элементов.</summary>
    [PreserveSig]
    int GetCount(out uint pdwNumItems);

    /// <summary>Элемент по индексу.</summary>
    [PreserveSig]
    int GetItemAt(uint dwIndex, [MarshalAs(UnmanagedType.Interface)] out IShellItem ppsi);

    /// <summary>Перечислитель элементов (не используется).</summary>
    [PreserveSig]
    int EnumItems(out IntPtr ppenumShellItems);
}

/// <summary>
/// IShellItem: отдельный элемент оболочки (файл или папка).
/// Порядок членов соответствует ShObjIdl_core.idl.
/// </summary>
[ComImport]
[Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IShellItem
{
    /// <summary>Привязка обработчика (не используется).</summary>
    [PreserveSig]
    int BindToHandler(IBindCtx? pbc, [In] ref Guid bhid, [In] ref Guid riid, out IntPtr ppvOut);

    /// <summary>Родительский элемент (не используется).</summary>
    [PreserveSig]
    int GetParent(out IShellItem ppsi);

    /// <summary>Отображаемое имя (путь файла).</summary>
    [PreserveSig]
    int GetDisplayName(SIGDN sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string? ppszName);

    /// <summary>Атрибуты (не используется).</summary>
    [PreserveSig]
    int GetAttributes(ulong sfgaoMask, out ulong psfgaoAttribs);

    /// <summary>Сравнение элементов (не используется).</summary>
    [PreserveSig]
    int Compare(IShellItem psi, uint hint, out int piOrder);
}
