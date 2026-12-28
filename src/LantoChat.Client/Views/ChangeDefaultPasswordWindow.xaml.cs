using System.Windows;
using LantoChat.Client.Services;
using LantoChat.Shared;

namespace LantoChat.Client.Views;

/// <summary>
/// Диалог при первом входе администратора с паролем по умолчанию.
/// Отправляет запрос смены пароля; при успехе сообщает новое состояние профиля.
/// </summary>
public partial class ChangeDefaultPasswordWindow : Window
{
    private readonly ApiClient _api;
    private readonly string? _sessionId;
    private readonly Action<UserDto> _onChanged;

    public ChangeDefaultPasswordWindow(ApiClient api, string? sessionId, Action<UserDto> onChanged)
    {
        InitializeComponent();
        _api = api;
        _sessionId = sessionId;
        _onChanged = onChanged;
        Loaded += (_, _) => NewPasswordBox.Focus();
    }

    private async void OnChangeClick(object sender, RoutedEventArgs e)
    {
        var newPassword = NewPasswordBox.Password;
        if (newPassword.Length < 6)
        {
            ErrorText.Text = LocalizationService.T("admin.default_password.short");
            return;
        }
        if (newPassword != ConfirmPasswordBox.Password)
        {
            ErrorText.Text = LocalizationService.T("admin.default_password.mismatch");
            return;
        }

        ErrorText.Text = "";
        ChangeButton.IsEnabled = false;
        try
        {
            var updated = await _api.ChangePasswordAsync(new ChangePasswordRequest
            {
                CurrentPassword = DefaultAdminCredentials.Password,
                NewPassword = newPassword,
                SessionId = _sessionId
            });
            _onChanged(updated);
            MessageBox.Show(this,
                LocalizationService.T("admin.default_password.changed"),
                LocalizationService.T("admin.title"),
                MessageBoxButton.OK, MessageBoxImage.Information);
            DialogResult = true;
        }
        catch (ApiException ex)
        {
            ErrorText.Text = ex.LocalizedMessage;
        }
        catch
        {
            ErrorText.Text = LocalizationService.T("admin.error");
        }
        finally
        {
            ChangeButton.IsEnabled = true;
        }
    }
}
