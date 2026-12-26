using System.Windows;
using System.Windows.Input;
using LantoChat.Client.Models;
using LantoChat.Client.Services;

namespace LantoChat.Client.Views;

/// <summary>
/// Окно настроек клиента: язык (мгновенное переключение без перезапуска),
/// трей, автоустановка обновлений, уведомления, клиентская очистка и срок хранения.
/// Каждое изменение сохраняется в %APPDATA%\LantoChat\settings.json сразу.
/// </summary>
public partial class SettingsWindow : Window
{
    /// <summary>Работающая копия настроек: поля не меняются в Current до явного сохранения.</summary>
    private readonly ClientSettings _settings;

    /// <summary>Флаг: значения загружаются в контролы и не должны трактоваться как изменения пользователя.</summary>
    private bool _loading;

    /// <summary>Таймер сокрытия надписи «Настройки сохранены».</summary>
    private int _savedTick;

    public SettingsWindow()
    {
        InitializeComponent();
        _settings = CopyOf(SettingsService.Instance.Current);
        Loaded += (_, _) => LoadIntoControls();
    }

    /// <summary>Снять копию текущих настроек.</summary>
    private static ClientSettings CopyOf(ClientSettings source) => new()
    {
        Language = source.Language,
        MinimizeToTray = source.MinimizeToTray,
        AutoInstallUpdatesOnExit = source.AutoInstallUpdatesOnExit,
        NotificationsEnabled = source.NotificationsEnabled,
        NotificationsOnlyPrimarySession = source.NotificationsOnlyPrimarySession,
        ClientCleanupEnabled = source.ClientCleanupEnabled,
        ClientCleanupRetentionDays = source.ClientCleanupRetentionDays,
        ShellMenuEnabled = source.ShellMenuEnabled,
    };

    /// <summary>Заполнить контролы из копии настроек.</summary>
    private void LoadIntoControls()
    {
        _loading = true;
        try
        {
            LanguageBox.SelectedValue = _settings.Language;
            MinimizeToTrayCheck.IsChecked = _settings.MinimizeToTray;
            AutoUpdatesCheck.IsChecked = _settings.AutoInstallUpdatesOnExit;
            NotificationsCheck.IsChecked = _settings.NotificationsEnabled;
            NotificationsPrimaryCheck.IsChecked = _settings.NotificationsOnlyPrimarySession;
            CleanupEnabledCheck.IsChecked = _settings.ClientCleanupEnabled;
            RetentionBox.Text = _settings.ClientCleanupRetentionDays.ToString();
            ShellMenuCheck.IsChecked = _settings.ShellMenuEnabled;
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>Смена языка: сохранить и применить мгновенно (LanguageChanged обновляет все окна).</summary>
    private void OnLanguageChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.Language = LanguageBox.SelectedValue as string ?? "auto";
        _ = SaveAsync(applyLanguage: true);
    }

    /// <summary>Изменение любого чекбокса.</summary>
    private void OnFlagChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.MinimizeToTray = MinimizeToTrayCheck.IsChecked == true;
        _settings.AutoInstallUpdatesOnExit = AutoUpdatesCheck.IsChecked == true;
        _settings.NotificationsEnabled = NotificationsCheck.IsChecked == true;
        _settings.NotificationsOnlyPrimarySession = NotificationsPrimaryCheck.IsChecked == true;
        _settings.ClientCleanupEnabled = CleanupEnabledCheck.IsChecked == true;
        _ = SaveAsync(applyLanguage: false);
    }

    /// <summary>
    /// Пункт контекстного меню Проводника включён/выключен:
    /// регистрируем или удаляем классический ключ и sparse-пакет modern-меню.
    /// </summary>
    private void OnShellMenuChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.ShellMenuEnabled = ShellMenuCheck.IsChecked == true;
        _ = SaveAsync(applyLanguage: false);

        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return;
        if (_settings.ShellMenuEnabled)
        {
            ShellContextMenu.Register(exe, LocalizationService.T("shell.send_to"));
            _ = ShellContextMenu.SyncModernAsync(exe, true);
        }
        else
        {
            ShellContextMenu.Unregister();
            _ = ShellContextMenu.SyncModernAsync(exe, false);
        }
    }

    /// <summary>Удалить пункты контекстного меню, оставшиеся от предыдущих версий.</summary>
    private void OnShellCleanupClick(object sender, RoutedEventArgs e)
    {
        var removed = ShellContextMenu.CleanupLegacy();
        ShellCleanupText.Text = removed > 0
            ? LocalizationService.T("settings.shell_cleanup_done", removed)
            : LocalizationService.T("settings.shell_cleanup_none");
        ShellCleanupText.Visibility = Visibility.Visible;
    }

    /// <summary>Срок хранения: ввод подтверждён потери фокуса (или Enter).</summary>
    private void OnRetentionChanged(object sender, RoutedEventArgs e) => ApplyRetention();

    private void OnRetentionKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ApplyRetention();
        e.Handled = true;
    }

    /// <summary>Прочитать и нормализовать срок хранения (1..3650 дней).</summary>
    private void ApplyRetention()
    {
        if (_loading) return;
        if (!int.TryParse(RetentionBox.Text.Trim(), out var days)) days = _settings.ClientCleanupRetentionDays;
        days = Math.Clamp(days, 1, 3650);
        _settings.ClientCleanupRetentionDays = days;
        RetentionBox.Text = days.ToString();
        _ = SaveAsync(applyLanguage: false);
    }

    /// <summary>Явное сохранение по кнопке (та же операция, что и при автоматическом сохранении).</summary>
    private void OnSaveClick(object sender, RoutedEventArgs e) => _ = SaveAsync(applyLanguage: true);

    /// <summary>Сохранить настройки на диск и (опционально) применить язык сразу.</summary>
    private async Task SaveAsync(bool applyLanguage)
    {
        try
        {
            await SettingsService.Instance.SaveAsync(_settings).ConfigureAwait(true);
            if (applyLanguage)
            {
                // Мгновенное переключение: XAML привязан к индексатору сервиса локализации.
                LocalizationService.Instance.ApplySetting(_settings.Language);
            }
            ShowSavedHint();
        }
        catch
        {
            // Не удалось записать settings.json — окно остаётся открытым, пользователь повторит.
        }
    }

    /// <summary>Показать «Настройки сохранены» на пару секунд.</summary>
    private void ShowSavedHint()
    {
        SavedText.Visibility = Visibility.Visible;
        var tick = ++_savedTick;
        _ = System.Threading.Tasks.Task.Delay(2000).ContinueWith(_ =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (tick == _savedTick) SavedText.Visibility = Visibility.Collapsed;
            });
        });
    }
}
