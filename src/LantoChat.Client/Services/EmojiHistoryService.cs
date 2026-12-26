using System.IO;
using System.Text.Json;

namespace LantoChat.Client.Services;

/// <summary>
/// История недавно использованных эмодзи: cache\emojis\recent.json (до 24 символов, без дублей).
/// Файл входит в категорию клиентской очистки emoji_history.
/// </summary>
public sealed class EmojiHistoryService
{
    /// <summary>Сколько последних эмодзи хранится в истории.</summary>
    public const int MaxRecent = 24;

    private static readonly Lazy<EmojiHistoryService> LazyInstance = new(() => new EmojiHistoryService());
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private List<string> _recent = new();

    /// <summary>Единственный экземпляр сервиса.</summary>
    public static EmojiHistoryService Instance => LazyInstance.Value;

    /// <summary>Путь к файлу истории.</summary>
    public string FilePath { get; } = Path.Combine(ClientPaths.EmojiCache, "recent.json");

    /// <summary>Недавние эмодзи (сначала самые свежие).</summary>
    public IReadOnlyList<string> Recent => _recent;

    /// <summary>История изменилась (добавлен эмодзи).</summary>
    public event EventHandler? Changed;

    private EmojiHistoryService() { }

    /// <summary>Загрузить историю с диска (отсутствующий или повреждённый файл → пустая история).</summary>
    public void Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                var list = JsonSerializer.Deserialize<List<string>>(json);
                if (list is not null)
                {
                    _recent = list.Where(s => !string.IsNullOrEmpty(s)).Distinct().Take(MaxRecent).ToList();
                }
            }
        }
        catch
        {
            _recent = new List<string>();
        }
    }

    /// <summary>Добавить эмодзи в начало истории и сохранить файл.</summary>
    public async Task AddAsync(string emoji)
    {
        if (string.IsNullOrEmpty(emoji)) return;
        _recent.Remove(emoji);
        _recent.Insert(0, emoji);
        if (_recent.Count > MaxRecent) _recent = _recent.Take(MaxRecent).ToList();

        Changed?.Invoke(this, EventArgs.Empty);

        await _saveLock.WaitAsync().ConfigureAwait(false);
        try
        {
            ClientPaths.Ensure(ClientPaths.EmojiCache);
            var tmp = FilePath + ".tmp";
            var json = JsonSerializer.Serialize(_recent);
            await File.WriteAllTextAsync(tmp, json).ConfigureAwait(false);
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch
        {
            // Ошибка записи истории не критична для работы чата.
        }
        finally
        {
            _saveLock.Release();
        }
    }
}
