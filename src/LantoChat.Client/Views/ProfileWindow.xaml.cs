using System.Windows;
using LantoChat.Client.Services;
using LantoChat.Client.ViewModels;

namespace LantoChat.Client.Views;

/// <summary>
/// Окно «Профиль»: собственный профиль пользователя, его сессии и сведения о клиентской очистке.
/// Данные загружаются с сервера при открытии окна (GET /api/users/me/profile).
/// </summary>
public partial class ProfileWindow : Window
{
    private readonly ProfileViewModel _vm;

    public ProfileWindow(ApiClient api, string? currentSessionId)
    {
        InitializeComponent();
        _vm = new ProfileViewModel(api, currentSessionId);
        DataContext = _vm;
        Loaded += async (_, _) => await _vm.LoadAsync();
        Closed += (_, _) => _vm.Detach();
    }
}
