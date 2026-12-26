using System.Windows;
using LantoChat.Client.Models;
using LantoChat.Client.Services;
using LantoChat.Client.ViewModels;
using LantoChat.Client.Views;
using LantoChat.Shared;

namespace LantoChat.Client;

/// <summary>
/// Точка входа WPF-приложения LantoChat.
/// На старте загружает настройки и применяет язык интерфейса (настройка → язык ОС → ru),
/// затем проверяет сохранённую сессию (auth.json) и показывает окно входа или главное окно.
/// </summary>
public partial class App : Application
{
    private ApiClient _api = null!;
    private WebSocketClient _ws = null!;

    /// <summary>Идёт переход между окнами (вход → чат, чат → вход): не завершать приложение при закрытии окна.</summary>
    private bool _switchInProgress;

    /// <summary>Стабильный идентификатор установки (мьютекс и pipe single-instance).</summary>
    private string _instanceId = "";

    /// <summary>Мьютекс единственного экземпляра Global\LantoChat.Client.&lt;InstallId&gt;.</summary>
    private Mutex? _mutex;

    /// <summary>Модель представления главного окна текущей сессии (для команд извне).</summary>
    private MainViewModel? _mainVm;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // Язык определяется до создания окон, чтобы не было мигания строк.
        var settings = SettingsService.Instance.Load();
        LocalizationService.Instance.ApplySetting(settings.Language);
        EmojiHistoryService.Instance.Load();

        // Скачанное обновление могло уже быть установлено — снять флаг установки при выходе.
        UpdateInstaller.ClearPendingIfInstalled();

        // Single-instance: второй экземпляр передаёт путь (--send) первому и завершается.
        _instanceId = SingleInstance.LoadOrCreateInstallId();
        _mutex = SingleInstance.AcquireMutex(_instanceId, out var isFirst);
        if (!isFirst)
        {
            var sendPath = ParseSendArg(e.Args);
            SingleInstance.TryNotify(_instanceId, sendPath);
            Shutdown();
            return;
        }

        // Основной экземпляр слушает pipe: показать окно и/или принять файл из меню Explorer.
        SingleInstance.Listen(_instanceId, OnExternalCommand);

        // Пункт контекстного меню Explorer: подпись на текущем языке, перезапись при смене языка.
        RegisterShellMenu();

        _api = new ApiClient();
        _ws = new WebSocketClient();

        // Клиентская очистка (server-driven + локальное расписание): загрузить состояние и стартовать цикл.
        LocalCleanupService.Instance.Init(_ws);

        try
        {
            var saved = AuthStore.Load();
            if (saved is not null)
            {
                _api.SetServer(saved.ServerUrl);
                _api.Token = saved.Token;

                try
                {
                    // Проверяем, что сохранённый токен ещё действителен.
                    var me = await _api.GetMeAsync();
                    saved.UserId = me.Id;
                    saved.Username = me.Username;
                    saved.DisplayName = me.DisplayName;
                    saved.Role = me.Role;
                    AuthStore.Save(saved);
                    ShowMain(saved);
                    return;
                }
                catch (ApiException ex) when (ex.StatusCode == 401)
                {
                    // Токен истёк или отозван — нужен повторный вход.
                    AuthStore.Clear();
                    saved = null;
                }
                catch
                {
                    // Сервер недоступен — покажем окно входа с заполненными полями.
                }
            }

            ShowLogin(saved);
        }
        catch (Exception)
        {
            ShowLogin(null);
        }
    }

    /// <summary>Разобрать аргумент запуска --send "&lt;путь&gt;" (пункт контекстного меню Explorer).</summary>
    private static string? ParseSendArg(string[] args) =>
        args is [var flag, var path, ..] && flag.Equals("--send", StringComparison.OrdinalIgnoreCase)
            ? path
            : null;

    /// <summary>
    /// Команда от второго экземпляра: показать главное окно и (если передан путь)
    /// отправить файл/папку в текущий чат.
    /// </summary>
    private void OnExternalCommand(string? path)
    {
        Dispatcher.Invoke(() =>
        {
            if (MainWindow is Window window) RestoreWindow(window);
            if (!string.IsNullOrWhiteSpace(path) && _mainVm is not null)
                _mainVm.EnqueueExternalFiles(new[] { path });
        });
    }

    /// <summary>Зарегистрировать пункт меню Explorer и перезаписывать его подпись при смене языка.</summary>
    private void RegisterShellMenu()
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return;

        void Update() => ShellContextMenu.Register(exe, LocalizationService.T("shell.send_to"));
        Update();
        LocalizationService.Instance.LanguageChanged += (_, _) => Update();
    }

    /// <summary>Открытое окно настроек (создаётся один раз, повторные запросы — поверх).</summary>
    private SettingsWindow? _settingsWindow;

    /// <summary>Показать окно настроек: одно на все источники (кнопка в шапке, трей).</summary>
    private void ShowSettings(Window owner)
    {
        if (_settingsWindow is { IsLoaded: true })
        {
            RestoreWindow(_settingsWindow);
            return;
        }

        _settingsWindow = new SettingsWindow { Owner = owner };
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    /// <summary>Открытое окно админ-панели (создаётся один раз, повторные запросы — поверх).</summary>
    private AdminWindow? _adminWindow;

    /// <summary>Показать админ-панель (одно окно на все источники).</summary>
    private void ShowAdmin(Window owner)
    {
        if (_adminWindow is { IsLoaded: true })
        {
            RestoreWindow(_adminWindow);
            return;
        }

        _adminWindow = new AdminWindow(_api) { Owner = owner };
        _adminWindow.Closed += (_, _) => _adminWindow = null;
        _adminWindow.Show();
        _adminWindow.Activate();
    }

    /// <summary>Показать окно входа. prefill — данные для предзаполнения (адрес сервера и логин).</summary>
    private void ShowLogin(AuthState? prefill)    {
        var vm = new LoginViewModel(_api, prefill);
        var window = new LoginWindow { DataContext = vm };
        vm.Succeeded += auth =>
        {
            _switchInProgress = true;
            try
            {
                AuthStore.Save(auth);
                window.Close();
                ShowMain(auth);
            }
            finally
            {
                _switchInProgress = false;
            }
        };

        window.Closed += (_, _) =>
        {
            if (!_switchInProgress && Windows.Count == 0) Shutdown();
        };

        MainWindow = window;
        window.Show();
    }

    /// <summary>Показать главное окно чата, иконку в трее, Toast-уведомления и запустить WebSocket-клиент.</summary>
    private void ShowMain(AuthState auth)
    {
        var settings = SettingsService.Instance;
        var vm = new MainViewModel(_api, _ws, auth);
        var window = new MainWindow { DataContext = vm };
        var tray = new TrayIconService();
        var toast = new ToastService();
        var exitRequested = false;
        var hintShown = false;

        // Уведомления о новых сообщениях: клик открывает окно и нужный чат.
        vm.NotificationRequested += (groupId, title, author, body) => toast.Show(groupId, title, author, body);

        // Окно собственного профиля: сессии (мультилогин) и сведения о клиентской очистке.
        vm.ProfileRequested += () =>
        {
            var profile = new ProfileWindow(_api, _ws.SessionId) { Owner = window };
            profile.Show();
        };

        // Профиль другого пользователя: администратор видит и может завершить его сессии.
        vm.UserProfileRequested += userId =>
        {
            var profile = new ProfileWindow(_api, _ws.SessionId, userId, auth.Role == "admin") { Owner = window };
            profile.Show();
        };
        toast.Clicked += groupId =>
        {
            RestoreWindow(window);
            vm.OpenGroup(groupId);
        };

        // Трей: открыть главное окно.
        tray.OpenRequested += () => RestoreWindow(window);

        // Настройки: из шапки главного окна и из меню трея (одно окно на все источники).
        vm.SettingsRequested += () => ShowSettings(window);
        tray.SettingsRequested += () => ShowSettings(window);

        // Админ-панель: только для роли admin (кнопка в левой панели).
        vm.AdminRequested += () => ShowAdmin(window);

        // Трей: проверить обновления (скачивание и установка — этап 26).
        tray.CheckUpdatesRequested += () => _ = CheckUpdatesAsync(window);

        // Трей: смена языка без перезапуска.
        tray.LanguageRequested += async lang =>
        {
            LocalizationService.Instance.SetLanguage(lang);
            var current = settings.Current;
            current.Language = lang;
            await settings.SaveAsync(current);
            tray.RefreshLocalization();
        };

        // Подписи трея обновляются при любой смене языка (в т.ч. из настроек).
        EventHandler languageHandler = (_, _) => tray.RefreshLocalization();
        LocalizationService.Instance.LanguageChanged += languageHandler;

        // Трей: выход из приложения (в обход сворачивания).
        tray.ExitRequested += () =>
        {
            exitRequested = true;
            window.Close();
        };

        // Закрытие окна крестиком: при включённой настройке прячемся в трей.
        window.Closing += (_, e) =>
        {
            if (!exitRequested && !_switchInProgress && settings.Current.MinimizeToTray)
            {
                e.Cancel = true;
                window.Hide();
                if (!hintShown)
                {
                    hintShown = true;
                    tray.ShowBalloon(LocalizationService.T("app.title"), LocalizationService.T("tray.minimized_hint"));
                }
            }
        };

        vm.LogoutRequested += async () =>
        {
            _switchInProgress = true;
            try
            {
                try { await _api.LogoutAsync(); } catch { /* сервер мог быть недоступен */ }
                await _ws.StopAsync();
                _api.Token = null;
                AuthStore.Clear();
                window.Close();
                ShowLogin(new AuthState { ServerUrl = auth.ServerUrl, Username = auth.Username });
            }
            finally
            {
                _switchInProgress = false;
            }
        };

        vm.TerminatedByAdmin += () =>
        {
            _switchInProgress = true;
            try
            {
                MessageBox.Show(window, LocalizationService.TE(ErrorKeys.SessionTerminated),
                    LocalizationService.T("app.title"), MessageBoxButton.OK, MessageBoxImage.Information);
                _ = _ws.StopAsync();
                _api.Token = null;
                AuthStore.Clear();
                window.Close();
                ShowLogin(new AuthState { ServerUrl = auth.ServerUrl, Username = auth.Username });
            }
            finally
            {
                _switchInProgress = false;
            }
        };

        window.Closed += (_, _) =>
        {
            LocalizationService.Instance.LanguageChanged -= languageHandler;
            tray.Dispose();
            toast.Dispose();
            if (!_switchInProgress && Windows.Count == 0) Shutdown();
        };

        MainWindow = window;
        _mainVm = vm;
        window.Show();
        _ = vm.StartAsync();
    }

    /// <summary>Освободить мьютекс единственного экземпляра и при включённой настройке установить обновление.</summary>
    protected override void OnExit(ExitEventArgs e)
    {
        // auto_install_updates_on_exit: заменить exe через апдейтер уже после завершения процесса.
        try
        {
            if (SettingsService.Instance.Current.AutoInstallUpdatesOnExit)
            {
                var pending = UpdateInstaller.TryGetPending();
                if (pending is not null)
                {
                    new UpdateInstaller().StartUpdater(pending.Path, pending.Sha256);
                    UpdateInstaller.ClearPending();
                }
            }
        }
        catch
        {
            // Не удалось запустить апдейтер — обновление останется на потом (проверка при выходе ещё раз).
        }

        if (_mutex is not null)
        {
            try { _mutex.ReleaseMutex(); } catch { /* уже освобождён */ }
            _mutex.Dispose();
        }
        base.OnExit(e);
    }

    /// <summary>Показать главное окно из трея и вывести его на передний план.</summary>
    private static void RestoreWindow(Window window)
    {
        if (!window.IsVisible) window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
        // Кратковременный Topmost гарантированно поднимает окно поверх остальных.
        window.Topmost = true;
        window.Topmost = false;
    }

    /// <summary>
    /// Проверка обновлений из меню трея: /api/client/check → при наличии обновления
    /// показывает changelog, скачивает файл (Range-докачка, SHA-256 до 3 попыток)
    /// и запускает LantoChat.Updater.exe. При обязательном обновлении (force)
    /// отказаться нельзя — окно без кнопки отмены.
    /// </summary>
    private async Task CheckUpdatesAsync(Window owner)
    {
        var caption = LocalizationService.T("updates.title");
        try
        {
            var check = await _api.CheckClientUpdateAsync(MachineInfoProvider.ClientVersion);
            if (!check.UpdateAvailable || string.IsNullOrEmpty(check.Version))
            {
                MessageBox.Show(owner, LocalizationService.T("updates.none"),
                    caption, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // Текст диалога: версия + список изменений на текущем языке.
            var text = string.Format(LocalizationService.T(
                check.ForceUpdate ? "updates.force_body" : "updates.available"), check.Version);
            if (!string.IsNullOrWhiteSpace(check.Changelog))
                text += "\n\n" + LocalizationService.T("updates.changelog") + "\n" + check.Changelog;

            if (check.ForceUpdate)
            {
                // Обязательное обновление: только «ОК», установка без возможности отказаться.
                MessageBox.Show(owner, text,
                    LocalizationService.T("updates.force_title"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else
            {
                var answer = MessageBox.Show(owner, text + "\n\n" + LocalizationService.T("updates.download_install"),
                    caption, MessageBoxButton.YesNo, MessageBoxImage.Information);
                if (answer != MessageBoxResult.Yes) return;
            }

            try
            {
                var installer = new UpdateInstaller();
                var path = await installer.DownloadAsync(_api, check).ConfigureAwait(true);

                MessageBox.Show(owner,
                    string.Format(LocalizationService.T("updates.ready"), check.Version),
                    caption, MessageBoxButton.OK, MessageBoxImage.Information);

                installer.StartUpdater(path, check.Sha256);
                // Апдейтер дождётся завершения этого процесса, заменит exe и перезапустит клиент.
                Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                MessageBox.Show(owner,
                    string.Format(LocalizationService.T("updates.download_error"), ex.Message),
                    caption, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (ApiException ex) when (ex.StatusCode == 426)
        {
            MessageBox.Show(owner, LocalizationService.TE(ErrorKeys.ClientVersionUnsupported),
                caption, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch
        {
            MessageBox.Show(owner, LocalizationService.T("updates.check_error"),
                caption, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
