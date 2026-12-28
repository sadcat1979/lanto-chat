using System.Windows;
using LantoChat.Client.Services;
using LantoChat.Client.ViewModels;
using LantoChat.Shared;
using Microsoft.Win32;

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
    public ProfileWindow(ApiClient api, string? currentSessionId, long? targetUserId = null,
        bool viewerIsAdmin = false, Action<UserDto>? onOwnProfileUpdated = null)
    {
        InitializeComponent();
        _vm = new ProfileViewModel(api, currentSessionId, targetUserId, viewerIsAdmin, onOwnProfileUpdated);
        DataContext = _vm;
        Loaded += async (_, _) => await _vm.LoadAsync();
        Closed += (_, _) => _vm.Detach();
    }

    private void OnChooseAvatarPhotoClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Images (*.png;*.jpg;*.jpeg;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif"
        };
        if (dialog.ShowDialog(this) == true) _ = _vm.SetAvatarPhotoAsync(dialog.FileName);
    }

    private void OnAvatarEmojiClick(object sender, RoutedEventArgs e)
    {
        AvatarEmojiPicker.Reload();
        AvatarEmojiPopup.IsOpen = !AvatarEmojiPopup.IsOpen;
    }

    private void OnAvatarEmojiSelected(string emoji)
    {
        AvatarEmojiPopup.IsOpen = false;
        _ = _vm.SetAvatarEmojiAsync(emoji);
    }

    private void OnRemoveAvatarClick(object sender, RoutedEventArgs e) => _ = _vm.RemoveAvatarAsync();
}
