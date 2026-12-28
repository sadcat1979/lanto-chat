using System.Windows;
using LantoChat.Client.Services;
using LantoChat.Client.ViewModels;
using Microsoft.Win32;

namespace LantoChat.Client.Views;

/// <summary>
/// Окно админ-панели: вкладки «Группы», «Сессии», «Серверные данные» (экспорт/импорт,
/// автоочистка сервера, публикация обновлений) и «Клиентские профили» (конфиг очистки,
/// ручной запуск, отчёты по машинам). Диалоги выбора файлов — здесь, в code-behind.
/// </summary>
public partial class AdminWindow : Window
{
    private readonly AdminViewModel _vm;

    public AdminWindow(ApiClient api)
    {
        InitializeComponent();
        _vm = new AdminViewModel(api);
        DataContext = _vm;
        Loaded += OnLoaded;
        Closed += (_, _) => _vm.Detach();
    }

    /// <summary>Первая загрузка данных всех вкладок.</summary>
    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        await _vm.LoadAsync();
    }

    /// <summary>Экспорт данных сервера: диалог сохранения ZIP.</summary>
    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Filter = "ZIP archives (*.zip)|*.zip",
            FileName = $"lantochat-export-{DateTime.Now:yyyyMMdd-HHmmss}.zip"
        };
        if (dialog.ShowDialog(this) != true) return;
        await _vm.ExportCommand.ExecuteAsync(dialog.FileName);
    }

    /// <summary>Импорт данных сервера: выбор ZIP + подтверждение (данные полностью заменяются).</summary>
    private async void OnImportClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "ZIP archives (*.zip)|*.zip" };
        if (dialog.ShowDialog(this) != true) return;

        var confirm = MessageBox.Show(this,
            LocalizationService.T("admin.server.import_confirm"),
            LocalizationService.T("admin.title"),
            MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        await _vm.ImportCommand.ExecuteAsync(dialog.FileName);
    }

    /// <summary>Выбрать exe-файл обновления для публикации.</summary>
    private void OnBrowseUpdateClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Executables (*.exe)|*.exe" };
        if (dialog.ShowDialog(this) == true)
            _vm.UpdateFilePath = dialog.FileName;
    }

    /// <summary>Удалить выбранного пользователя после подтверждения.</summary>
    private async void OnDeleteUserClick(object sender, RoutedEventArgs e)
    {
        if (_vm.SelectedUserRow is not { } target) return;
        var confirm = MessageBox.Show(this,
            LocalizationService.T("admin.users.delete_confirm", target.Username),
            LocalizationService.T("admin.title"),
            MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm == MessageBoxResult.Yes) await _vm.DeleteSelectedUserAsync();
    }
}
