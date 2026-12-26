using System.Windows;
using LantoChat.Client.ViewModels;

namespace LantoChat.Client.Views;

/// <summary>Окно входа/регистрации.</summary>
public partial class LoginWindow : Window
{
    public LoginWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => UsernameBox.Focus();
    }

    /// <summary>PasswordBox не поддерживает привязку — передаём пароль в модель представления вручную.</summary>
    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is LoginViewModel vm && sender is System.Windows.Controls.PasswordBox box)
            vm.Password = box.Password;
    }
}
