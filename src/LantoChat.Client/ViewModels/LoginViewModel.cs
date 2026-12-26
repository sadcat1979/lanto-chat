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
    }

    /// <summary>Кнопки доступны, когда нет активного запроса.</summary>
    public bool IsNotBusy => !IsBusy;

    /// <summary>Подпись кнопки переключения языка: язык, на который переключимся.</summary>
    public string LanguageSwitchText => LocalizationService.Instance.CurrentLanguage == "en"
        ? LocalizationService.T("language.ru")
        : LocalizationService.T("language.en");

    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(IsNotBusy));

    private void OnLanguageChanged(object? sender, EventArgs e) => OnPropertyChanged(nameof(LanguageSwitchText));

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

        if (server.Length == 0 || username.Length == 0 || password.Length == 0)
        {
            ErrorMessage = LocalizationService.TE(ErrorKeys.ValidationFailed);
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
                Role = response.User.Role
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
