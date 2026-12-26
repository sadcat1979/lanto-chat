using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using LantoChat.Client.ViewModels;

namespace LantoChat.Client.Views;

/// <summary>
/// Диалог выбора получателя для файлов/папок из контекстного меню Explorer:
/// пользователь сам выбирает чат, в который уйдут вложения (вместо «текущего» чата).
/// </summary>
public partial class RecipientPickerWindow : Window
{
    /// <summary>Представление списка чатов с фильтром по поисковой строке.</summary>
    private readonly ICollectionView _view;

    /// <summary>Выбранный пользователем чат (действителен при DialogResult == true).</summary>
    public GroupItemViewModel? ChosenGroup { get; private set; }

    /// <summary>Создать диалог для списка путей (файлы и/или папки).</summary>
    public RecipientPickerWindow(MainViewModel vm, IReadOnlyList<string> paths)
    {
        InitializeComponent();

        // Имена отправляемых вложений (папки показываем с пометкой .zip — как уйдёт на сервер).
        FilesText.Text = string.Join("\n", paths.Select(DisplayName));

        // Список чатов — живая коллекция MainViewModel: если она ещё догружается, обновится сама.
        _view = CollectionViewSource.GetDefaultView(vm.Groups);
        _view.Filter = FilterGroup;
        GroupsList.ItemsSource = _view;

        // По умолчанию — текущий чат, если он есть; иначе первый в списке.
        if (vm.SelectedGroup is not null) GroupsList.SelectedItem = vm.SelectedGroup;
        if (GroupsList.SelectedItem is null && _view.Cast<object>().Any())
            GroupsList.SelectedIndex = 0;

        UpdateState();
        Loaded += (_, _) => SearchBox.Focus();
    }

    /// <summary>Имя вложения для списка: у папок — с расширением .zip.</summary>
    private static string DisplayName(string path)
    {
        try
        {
            var trimmed = Path.TrimEndingDirectorySeparator(path);
            var name = Path.GetFileName(trimmed);
            return Directory.Exists(path) ? name + ".zip" : name;
        }
        catch
        {
            return path;
        }
    }

    /// <summary>Фильтр списка чатов по поисковой строке (по отображаемому имени).</summary>
    private bool FilterGroup(object obj)
    {
        if (obj is not GroupItemViewModel group) return false;
        var query = SearchBox?.Text?.Trim();
        if (string.IsNullOrEmpty(query)) return true;
        return group.DisplayName.Contains(query, StringComparison.CurrentCultureIgnoreCase);
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        _view.Refresh();
        UpdateState();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateState();

    /// <summary>Двойной клик по чату — сразу отправить.</summary>
    private void OnListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (GroupsList.SelectedItem is GroupItemViewModel) Confirm();
    }

    private void OnSendClick(object sender, RoutedEventArgs e) => Confirm();

    /// <summary>Подтвердить выбор: запомнить чат и закрыть диалог с DialogResult = true.</summary>
    private void Confirm()
    {
        if (GroupsList.SelectedItem is not GroupItemViewModel group) return;
        ChosenGroup = group;
        DialogResult = true;
    }

    /// <summary>Состояние кнопки «Отправить» и подсказки «чаты не найдены».</summary>
    private void UpdateState()
    {
        var hasSelection = GroupsList.SelectedItem is GroupItemViewModel;
        SendButton.IsEnabled = hasSelection;
        EmptyText.Visibility = _view.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
    }
}
