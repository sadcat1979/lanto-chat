namespace LantoChat.Client.ViewModels;

/// <summary>Вариант получателя файлов в диалоге из контекстного меню: пользователь или группа.</summary>
public sealed class RecipientItemViewModel
{
    public bool IsUser { get; init; }
    public long Id { get; init; }
    public string DisplayName { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public bool SearchMatches(string query) =>
        DisplayName.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || Subtitle.Contains(query, StringComparison.CurrentCultureIgnoreCase);
}
