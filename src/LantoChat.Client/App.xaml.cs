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

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // Язык определяется до создания окон, чтобы не было мигания строк.
        var settings = SettingsService.Instance.Load();
        LocalizationService.Instance.ApplySetting(settings.Language);

        _api = new ApiClient();
        _ws = new WebSocketClient();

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

    /// <summary>Показать окно входа. prefill — данные для предзаполнения (адрес сервера и логин).</summary>
    private void ShowLogin(AuthState? prefill)
    {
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

    /// <summary>Показать главное окно чата и запустить WebSocket-клиент.</summary>
    private void ShowMain(AuthState auth)
    {
        var vm = new MainViewModel(_api, _ws, auth);
        var window = new MainWindow { DataContext = vm };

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
            // Закрытие главного окна крестиком завершает приложение (сворачивание в трей — этап 16).
            if (!_switchInProgress && Windows.Count == 0) Shutdown();
        };

        MainWindow = window;
        window.Show();
        _ = vm.StartAsync();
    }
}
