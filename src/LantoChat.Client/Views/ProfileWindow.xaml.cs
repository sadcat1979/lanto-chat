using System.Windows;
using LantoChat.Client.Services;
using LantoChat.Client.ViewModels;

namespace LantoChat.Client.Views;

/// <summary>
/// Окно «Профиль»: собственный профиль пользователя или профиль другого пользователя
/// (данные, сессии, для администратора — завершение активных сессий).
/// Данные загружаются с сервера при открытии окна.
/// </summary>
public partial class ProfileWindow : Window
{
    private readonly ProfileViewModel _vm;

    /// <param name="api">Клиент REST API.</param>
    /// <param name="currentSessionId">Идентификатор текущей WS-сессии.</param>
    /// <param name="targetUserId">null — собственный профиль; иначе — профиль другого пользователя.</param>
    /// <param name="viewerIsAdmin">Текущий пользователь — администратор.</param>
    public ProfileWindow(ApiClient api, string? currentSessionId, long? targetUserId = null, bool viewerIsAdmin = false)
    {
        InitializeComponent();
        _vm = new ProfileViewModel(api, currentSessionId, targetUserId, viewerIsAdmin);
        DataContext = _vm;
        Loaded += async (_, _) => await _vm.LoadAsync();
        Closed += (_, _) => _vm.Detach();
    }
}
