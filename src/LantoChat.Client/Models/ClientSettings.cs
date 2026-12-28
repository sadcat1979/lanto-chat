namespace LantoChat.Client.Models;

/// <summary>Пользовательские настройки клиента (%APPDATA%\LantoChat\settings.json).</summary>
public sealed class ClientSettings
{
    /// <summary>Язык интерфейса: "auto" (по ОС), "ru" или "en".</summary>
    public string Language { get; set; } = "auto";

    /// <summary>Сворачивать в системный трей вместо закрытия.</summary>
    public bool MinimizeToTray { get; set; } = true;

    /// <summary>Устанавливать скачанное обновление при выходе.</summary>
    public bool AutoInstallUpdatesOnExit { get; set; } = true;

    /// <summary>Показывать Toast-уведомления о новых сообщениях.</summary>
    public bool NotificationsEnabled { get; set; } = true;

    /// <summary>Показывать уведомления только в основной (первой) сессии пользователя.</summary>
    public bool NotificationsOnlyPrimarySession { get; set; }

    /// <summary>Разрешить очистку клиентских данных при недоступности сервера (локальный fallback).</summary>
    public bool ClientCleanupEnabled { get; set; } = true;

    /// <summary>Локальный срок хранения данных для fallback-очистки, дней.</summary>
    public int ClientCleanupRetentionDays { get; set; } = 30;

    /// <summary>Показывать пункт «Отправить в LantoChat» в контекстном меню Проводника.</summary>
    public bool ShellMenuEnabled { get; set; } = true;

    /// <summary>Автозапуск клиента вместе с Windows (по умолчанию включён).</summary>
    public bool AutoStart { get; set; } = true;

    /// <summary>Ширина панели групп/чатов в главном окне, px.</summary>
    public double GroupsPaneWidth { get; set; } = 270;

    /// <summary>Ширина правой панели участников/профиля, px.</summary>
    public double RightPanelWidth { get; set; } = 260;

    /// <summary>Показывать ли правую панель участников/профиля.</summary>
    public bool RightPanelOpen { get; set; } = true;
}
