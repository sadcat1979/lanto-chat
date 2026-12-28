using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LantoChat.Client.Models;
using LantoChat.Client.Services;
using LantoChat.Shared;

namespace LantoChat.Client.ViewModels;

/// <summary>
/// Модель представления окна входа: сервер, логин, пароль, вход и регистрация.
/// При успехе поднимает событие Succeeded с новым состоянием авторизации.
/// </summary>
public sealed partial class LoginViewModel : ObservableObject
{
    private readonly ApiClient _api;

    [ObservableProperty]
    private string _serverUrl = "http://localhost:7800";

    [ObservableProperty]
    private string _username = "";

    [ObservableProperty]
    private string _displayName = "";

    [ObservableProperty]
    private string _password = "";

    [ObservableProperty]
    private string _errorMessage = "";

    [ObservableProperty]
    private bool _isBusy;

    /// <summary>Открыта ли самостоятельная регистрация на сервере (кнопка «Регистрация»).</summary>
    [ObservableProperty]
    private bool _registrationEnabled;

    /// <summary>Автозапуск клиента вместе с Windows (галка прямо на форме входа).</summary>
    [ObservableProperty]
    private bool _autoStart = SettingsService.Instance.Current.AutoStart;

    /// <summary>Переключение галки автозапуска: применить ключ реестра и сохранить настройку.</summary>
    partial void OnAutoStartChanged(bool value)
    {
        var settings = SettingsService.Instance.Current;
        if (settings.AutoStart == value) return;
        settings.AutoStart = value;
        AutoStartService.Apply(value);
        _ = SettingsService.Instance.SaveAsync(settings);
    }

    /// <summary>Успешный вход/регистрация: новое состояние авторизации.</summary>
    public event Action<AuthState>? Succeeded;

    public LoginViewModel(ApiClient api, AuthState? prefill)
    {
        _api = api;
        if (prefill is not null)
        {
            ServerUrl = prefill.ServerUrl;
            Username = prefill.Username;
        }
        LocalizationService.Instance.LanguageChanged += OnLanguageChanged;
        _ = LoadRegistrationStatusAsync();
    }

    /// <summary>
    /// Узнать на сервере, открыта ли самостоятельная регистрация
    /// (после первого администратора она закрыта по умолчанию).
    /// При недоступности сервера кнопку регистрации не прячем — решит сам сервер.
    /// </summary>
    private async Task LoadRegistrationStatusAsync()
    {
        try
        {
            _api.SetServer(ServerUrl.Trim());
            var status = await _api.GetRegistrationStatusAsync();
            RegistrationEnabled = status.Enabled;
        }
        catch
        {
            // Сервер недоступен — достоверно разрешить регистрацию нельзя, поле имени скрыто.
            RegistrationEnabled = false;
        }
    }

    /// <summary>Кнопки доступны, когда нет активного запроса.</summary>
    public bool IsNotBusy => !IsBusy;

    /// <summary>Подпись кнопки переключения языка: язык, на который переключимся.</summary>
    public string LanguageSwitchText => LocalizationService.Instance.CurrentLanguage == "en"
        ? LocalizationService.T("language.ru")
        : LocalizationService.T("language.en");

    /// <summary>Версия клиента на форме входа (вместо подзаголовка «Вход в LantoChat»).</summary>
    public string VersionText => LocalizationService.T("login.version") + " " + MachineInfoProvider.ClientVersion;

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(IsNotBusy));

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(LanguageSwitchText));
        OnPropertyChanged(nameof(VersionText));
    }

    [RelayCommand]
    private Task SignInAsync() => SubmitAsync(register: false);

    [RelayCommand]
    private Task SignUpAsync() => SubmitAsync(register: true);

    /// <summary>Переключить язык интерфейса ru ↔ en и сохранить настройку.</summary>
    [RelayCommand]
    private async Task ToggleLanguageAsync()
    {
        var next = LocalizationService.Instance.CurrentLanguage == "en" ? "ru" : "en";
        LocalizationService.Instance.SetLanguage(next);

        var settings = SettingsService.Instance.Current;
        settings.Language = next;
        try
        {
            await SettingsService.Instance.SaveAsync(settings);
        }
        catch
        {
            // Ошибка сохранения настроек не должна мешать смене языка.
        }
    }

    private async Task SubmitAsync(bool register)
    {
        if (IsBusy) return;

        ErrorMessage = "";
        var server = ServerUrl.Trim();
        var username = Username.Trim();
        var password = Password;

        if (server.Length == 0)
        {
            ErrorMessage = LocalizationService.T("login.error_server_required");
            return;
        }
        if (username.Length == 0)
        {
            ErrorMessage = LocalizationService.T("login.error_username_required");
            return;
        }
        if (password.Length == 0)
        {
            ErrorMessage = LocalizationService.T("login.error_password_required");
            return;
        }

        IsBusy = true;
        try
        {
            _api.SetServer(server);

            AuthResponse response;
            if (register)
            {
                var displayName = string.IsNullOrWhiteSpace(DisplayName) ? username : DisplayName.Trim();
                response = await _api.RegisterAsync(new RegisterRequest
                {
                    Username = username,
                    DisplayName = displayName,
                    Password = password
                });
            }
            else
            {
                response = await _api.LoginAsync(new LoginRequest { Username = username, Password = password });
            }

            _api.Token = response.Token;
            Succeeded?.Invoke(new AuthState
            {
                ServerUrl = _api.BaseUrl,
                Token = response.Token,
                UserId = response.User.Id,
                Username = response.User.Username,
                DisplayName = response.User.DisplayName,
                Role = response.User.Role,
                IsDefaultPassword = response.User.IsDefaultPassword
            });
        }
        catch (ApiException ex)
        {
            ErrorMessage = ex.StatusCode == 0 ? LocalizationService.T("login.error_server") : ex.LocalizedMessage;
        }
        catch (Exception)
        {
            ErrorMessage = LocalizationService.T("login.error_server");
        }
        finally
        {
            IsBusy = false;
        }
    }
}
