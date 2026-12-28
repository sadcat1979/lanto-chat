using System.Windows;
using System.Text.Json;
using System.IO;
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

    /// <summary>Состояние входа текущей сессии (обновляется при переименовании/смене пароля).</summary>
    private AuthState? _auth;

    /// <summary>Пути из контекстного меню, пришедшие до готовности главного окна (например, во время входа).</summary>
    private readonly List<string> _pendingExternalPaths = new();

    /// <summary>1 — уже выполняется проверка/скачивание/установка обновления (защита от параллельных запусков).</summary>
    private int _updateBusy;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // Язык определяется до создания окон, чтобы не было мигания строк.
        var settings = SettingsService.Instance.Load();
        LocalizationService.Instance.ApplySetting(settings.Language);
        EmojiHistoryService.Instance.Load();

        // Автозапуск (по умолчанию включён): привести ключ реестра в соответствие с настройкой.
        AutoStartService.Apply(settings.AutoStart);

        // Скачанное обновление могло уже быть установлено — снять флаг установки при выходе.
        UpdateInstaller.ClearPendingIfInstalled();

        // Single-instance: второй экземпляр передаёт пути (--send) первому и завершается.
        _instanceId = SingleInstance.LoadOrCreateInstallId();
        _mutex = SingleInstance.AcquireMutex(_instanceId, out var isFirst);
        if (!isFirst)
        {
            var sendPaths = ParseSendArgs(e.Args);
            SingleInstance.TryNotify(_instanceId, sendPaths);
            Shutdown();
            return;
        }

        // Основной экземпляр слушает pipe: показать окно и/или принять файлы из меню Explorer.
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
                    saved.IsDefaultPassword = me.IsDefaultPassword;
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
                catch (Exception ex)
                {
                    // Сервер недоступен — покажем окно входа с заполненными полями.
                    LogClientError("saved-session", ex);
                }
            }

            ShowLogin(saved);
        }
        catch (Exception ex)
        {
            LogClientError("startup", ex);
            ShowLogin(null);
        }
    }

    /// <summary>Разобрать аргументы запуска --send "&lt;путь1&gt;" "&lt;путь2&gt;" … (пункт контекстного меню Explorer).</summary>
    private static string[] ParseSendArgs(string[] args)
    {
        if (args.Length < 2 || !args[0].Equals("--send", StringComparison.OrdinalIgnoreCase))
            return Array.Empty<string>();
        return args.Skip(1).Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
    }

    /// <summary>
    /// Команда от второго экземпляра: показать главное окно и (если переданы пути)
    /// предложить выбрать получателя для файлов/папок из контекстного меню.
    /// </summary>
    private void OnExternalCommand(string[] paths)
    {
        Dispatcher.Invoke(() =>
        {
            if (MainWindow is Window window) RestoreWindow(window);
            if (_mainVm is null)
            {
                // Главное окно ещё не создано (идёт вход) — отправим после входа.
                _pendingExternalPaths.AddRange(paths);
                return;
            }
            if (paths.Length > 0) _mainVm.EnqueueExternalFiles(paths);
        });
    }

    /// <summary>
    /// Диалог выбора получателя для файлов из контекстного меню Explorer:
    /// файлы уходят только в чат, выбранный пользователем.
    /// </summary>
    private void ShowRecipientPicker(Window owner, MainViewModel vm, IReadOnlyList<string> paths)
    {
        RestoreWindow(owner);
        var picker = new RecipientPickerWindow(vm, paths) { Owner = owner };
        if (picker.ShowDialog() == true && picker.ChosenGroup is not null)
            _ = vm.SendFilesToGroupAsync(picker.ChosenGroup, paths);
    }

    /// <summary>Зарегистрировать пункт меню Explorer и перезаписывать его подпись при смене языка.</summary>
    private void RegisterShellMenu()
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return;

        void Update()
        {
            if (SettingsService.Instance.Current.ShellMenuEnabled)
            {
                ShellContextMenu.Register(exe, LocalizationService.T("shell.send_to"));
            }
            else
            {
                ShellContextMenu.Unregister();
            }
            // Мусор от предыдущих версий убираем при любом состоянии пункта меню.
            ShellContextMenu.CleanupLegacy();
        }

        Update();
        // Modern-часть (Windows 11): привести sparse-пакет в соответствие с настройкой в фоне.
        _ = ShellContextMenu.SyncModernAsync(exe, SettingsService.Instance.Current.ShellMenuEnabled);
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

        // Администратор с паролем по умолчанию при входе в админ-консоль получает запрос на смену пароля.
        if (_auth is { IsDefaultPassword: true, Role: "admin" })
        {
            var prompt = new ChangeDefaultPasswordWindow(_api, _ws.SessionId,
                updated => _mainVm?.ApplyOwnProfile(updated)) { Owner = owner };
            prompt.ShowDialog();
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
            catch (Exception ex)
            {
                LogClientError("login", ex);
                throw;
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
        _auth = auth;
        var settings = SettingsService.Instance;
        var vm = new MainViewModel(_api, _ws, auth);
        var window = new MainWindow { DataContext = vm };
        var tray = new TrayIconService();
        var toast = new ToastService();
        var exitRequested = false;
        var hintShown = false;

        // Уведомления о новых сообщениях: клик открывает окно и нужный чат.
        vm.NotificationRequested += (groupId, title, author, body) => toast.Show(groupId, title, author, body);

        // Красный бейдж на иконке в трее при наличии непрочитанных сообщений.
        vm.UnreadStateChanged += tray.SetUnread;

        // Окно собственного профиля: сессии (мультилогин) и сведения о клиентской очистке.
        vm.ProfileRequested += () =>
        {
            var profile = new ProfileWindow(_api, _ws.SessionId,
                onOwnProfileUpdated: updated => _mainVm?.ApplyOwnProfile(updated)) { Owner = window };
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

        // Автообновление: после каждого подключения/переподключения, а также
        // по push от сервера в момент публикации новой версии.
        void OnUpdateCheckTriggered()
        {
            _ = CheckUpdatesAutomaticallyAsync(tray);
        }
        _ws.Connected += OnUpdateCheckTriggered;
        void OnUpdateMessage(string type, JsonElement root)
        {
            if (type == WsMessageTypes.ClientUpdateAvailable) OnUpdateCheckTriggered();
        }
        _ws.MessageReceived += OnUpdateMessage;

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
                _auth = null;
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
                _auth = null;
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
            _ws.Connected -= OnUpdateCheckTriggered;
            _ws.MessageReceived -= OnUpdateMessage;
            tray.Dispose();
            toast.Dispose();
            if (!_switchInProgress && Windows.Count == 0) Shutdown();
        };

        // Файлы из контекстного меню Explorer: диалог выбора получателя.
        vm.ExternalSendRequested += paths => ShowRecipientPicker(window, vm, paths);

        MainWindow = window;
        _mainVm = vm;
        window.Show();
        _ = vm.StartAsync();

        // Пути, пришедшие до входа в аккаунт, — предложить выбрать получателя сейчас.
        if (_pendingExternalPaths.Count > 0)
        {
            var pending = _pendingExternalPaths.ToArray();
            _pendingExternalPaths.Clear();
            vm.EnqueueExternalFiles(pending);
        }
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
        if (Interlocked.Exchange(ref _updateBusy, 1) != 0) return;
        try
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
                // Установка уже запущена и произойдёт сразу после выхода. Убираем pending,
                // чтобы OnExit не запустил второй апдейтер и не устроил гонку замены файла.
                UpdateInstaller.ClearPending();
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
        finally
        {
            Volatile.Write(ref _updateBusy, 0);
        }
    }

    /// <summary>
    /// Автоматическое обновление подключённого клиента: проверка версии на сервере,
    /// скачивание с проверкой SHA-256, запуск апдейтера и перезапуск на новой версии.
    /// Запускается при каждом подключении/переподключении и по push-событию публикации.
    /// </summary>
    private async Task CheckUpdatesAutomaticallyAsync(TrayIconService tray)
    {
        if (!SettingsService.Instance.Current.AutoInstallUpdatesOnExit) return;
        if (Interlocked.Exchange(ref _updateBusy, 1) != 0) return;
        try
        {
            if (!SettingsService.Instance.Current.AutoInstallUpdatesOnExit) return;

            var check = await _api.CheckClientUpdateAsync(MachineInfoProvider.ClientVersion).ConfigureAwait(false);
            if (!check.UpdateAvailable || string.IsNullOrEmpty(check.Version)
                || string.IsNullOrEmpty(check.Sha256))
                return;

            var installer = new UpdateInstaller();
            var path = await installer.DownloadAsync(_api, check).ConfigureAwait(false);

            // Пользователь мог выключить автообновление, пока файл скачивался.
            if (!SettingsService.Instance.Current.AutoInstallUpdatesOnExit) return;

            try
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    tray.ShowBalloon(LocalizationService.T("app.title"),
                        string.Format(LocalizationService.T("updates.auto_installing"), check.Version));
                });
            }
            catch
            {
                // Уведомление не должно мешать установке.
            }

            installer.StartUpdater(path, check.Sha256);
            // Установка уже запущена; не позволяем OnExit запустить второй апдейтер.
            UpdateInstaller.ClearPending();
            await Dispatcher.InvokeAsync(() => Application.Current.Shutdown());
        }
        catch
        {
            // Нет связи или временная ошибка — повторим при следующем подключении/публикации.
        }
        finally
        {
            Volatile.Write(ref _updateBusy, 0);
        }
    }

    /// <summary>Записать неожиданную ошибку запуска/входа в logs\startup-error.log (без секретов).</summary>
    private static void LogClientError(string stage, Exception ex)
    {
        try
        {
            ClientPaths.Ensure(ClientPaths.Logs);
            File.AppendAllText(Path.Combine(ClientPaths.Logs, "startup-error.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{stage}]{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
            // Журнал не должен маскировать исходную ошибку.
        }
    }

}
