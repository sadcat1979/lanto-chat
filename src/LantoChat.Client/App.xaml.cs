using System.Windows;
using LantoChat.Client.Services;

namespace LantoChat.Client;

/// <summary>
/// Точка входа WPF-приложения LantoChat.
/// На старте загружает настройки и применяет язык интерфейса (настройка → язык ОС → ru).
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Язык определяется до создания главного окна, чтобы не было мигания строк.
        var settings = SettingsService.Instance.Load();
        LocalizationService.Instance.ApplySetting(settings.Language);
    }
}
