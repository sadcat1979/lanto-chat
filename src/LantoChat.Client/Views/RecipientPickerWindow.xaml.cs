using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using LantoChat.Client.Services;
using LantoChat.Client.ViewModels;

namespace LantoChat.Client.Views;

/// <summary>
/// Диалог выбора получателя для файлов/папок из контекстного меню Explorer:
/// пользователь выбирает конкретную группу или пользователя (приватный чат).
/// </summary>
public partial class RecipientPickerWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly ObservableCollection<RecipientItemViewModel> _items = new();
    private readonly ICollectionView _view;

    /// <summary>Выбранный получатель (действителен при DialogResult == true).</summary>
    public RecipientItemViewModel? ChosenRecipient { get; private set; }

    public RecipientPickerWindow(MainViewModel vm, IReadOnlyList<string> paths)
    {
        _vm = vm;
        InitializeComponent();

        FilesText.Text = string.Join("\n", paths.Select(DisplayName));
        AddGroups();
        _view = CollectionViewSource.GetDefaultView(_items);
        _view.Filter = FilterRecipient;
        GroupsList.ItemsSource = _view;
        SelectDefault();
        UpdateState();

        Loaded += async (_, _) =>
        {
            SearchBox.Focus();
            await LoadRecipientsAsync();
        };
    }

    private static LocalizationService Loc => LocalizationService.Instance;

    private void AddGroups()
    {
        foreach (var group in _vm.Groups.Where(g => !g.IsPrivate))
        {
            if (_items.Any(i => !i.IsUser && i.Id == group.Id)) continue;
            _items.Add(new RecipientItemViewModel
            {
                IsUser = false,
                Id = group.Id,
                DisplayName = group.DisplayName,
                Subtitle = Loc["send.pick.group"]
            });
        }
    }

    /// <summary>Догрузить пользователей сервера (каждому соответствует приватный чат).</summary>
    private async Task LoadRecipientsAsync()
    {
        var users = await _vm.GetRecipientUsersAsync();
        AddGroups();
        foreach (var user in users
                     .Where(u => u.Id != _vm.CurrentUserId)
                     .OrderBy(u => string.IsNullOrWhiteSpace(u.DisplayName) ? u.Username : u.DisplayName,
                         StringComparer.CurrentCultureIgnoreCase))
        {
            if (_items.Any(i => i.IsUser && i.Id == user.Id)) continue;
            _items.Add(new RecipientItemViewModel
            {
                IsUser = true,
                Id = user.Id,
                DisplayName = string.IsNullOrWhiteSpace(user.DisplayName) ? user.Username : user.DisplayName,
                Subtitle = Loc.Format("send.pick.user", "@" + user.Username)
            });
        }
        _view.Refresh();
        SelectDefault();
        UpdateState();
    }

    private void SelectDefault()
    {
        if (GroupsList.SelectedItem is RecipientItemViewModel) return;
        var selected = _vm.SelectedGroup;
        RecipientItemViewModel? preferred = null;
        if (selected is { IsPrivate: true, PrivatePartnerId: long partnerId })
            preferred = _items.FirstOrDefault(i => i.IsUser && i.Id == partnerId);
        else if (selected is not null)
            preferred = _items.FirstOrDefault(i => !i.IsUser && i.Id == selected.Id);
        if (preferred is not null) GroupsList.SelectedItem = preferred;
        if (GroupsList.SelectedItem is null && _items.Count > 0) GroupsList.SelectedIndex = 0;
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

    /// <summary>Фильтр по имени пользователя/группы и логину.</summary>
    private bool FilterRecipient(object obj)
    {
        if (obj is not RecipientItemViewModel item) return false;
        var query = SearchBox?.Text?.Trim();
        return string.IsNullOrEmpty(query) || item.SearchMatches(query);
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        _view.Refresh();
        UpdateState();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateState();

    private void OnListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (GroupsList.SelectedItem is RecipientItemViewModel) Confirm();
    }

    private void OnSendClick(object sender, RoutedEventArgs e) => Confirm();

    private void Confirm()
    {
        if (GroupsList.SelectedItem is not RecipientItemViewModel recipient) return;
        ChosenRecipient = recipient;
        DialogResult = true;
    }

    private void UpdateState()
    {
        var hasSelection = GroupsList.SelectedItem is RecipientItemViewModel;
        SendButton.IsEnabled = hasSelection;
        EmptyText.Visibility = _view.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
    }
}
