using System.IO;
using System.Text.Json;
using LantoChat.Client.Models;
using LantoChat.Shared;

namespace LantoChat.Client.Services;

/// <summary>
/// Хранилище настроек клиента в %APPDATA%\LantoChat\settings.json.
/// Запись атомарная: сначала во временный файл, затем замена.
/// </summary>
public sealed class SettingsService
{
    private static readonly Lazy<SettingsService> LazyInstance = new(() => new SettingsService());
    private readonly SemaphoreSlim _saveLock = new(1, 1);

    /// <summary>Единственный экземпляр сервиса настроек.</summary>
    public static SettingsService Instance => LazyInstance.Value;

    /// <summary>Полный путь к файлу настроек.</summary>
    public string SettingsFilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "LantoChat", "settings.json");

    /// <summary>Текущие настройки. После Load() всегда не null.</summary>
    public ClientSettings Current { get; private set; } = new();

    /// <summary>Событие изменения настроек (подписчики обновляют UI).</summary>
    public event EventHandler<ClientSettings>? Changed;

    private SettingsService() { }

    /// <summary>Загрузить настройки с диска (при отсутствии файла — значения по умолчанию).</summary>
    public ClientSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                var json = File.ReadAllText(SettingsFilePath);
                var loaded = JsonSerializer.Deserialize<ClientSettings>(json, JsonDefaults.Options);
                if (loaded is not null)
                {
                    // Нормализация значений, которые могли быть повреждены вручную.
                    if (loaded.Language is not ("auto" or "ru" or "en")) loaded.Language = "auto";
                    if (loaded.ClientCleanupRetentionDays <= 0) loaded.ClientCleanupRetentionDays = 30;
                    if (double.IsNaN(loaded.GroupsPaneWidth) || loaded.GroupsPaneWidth < 180 || loaded.GroupsPaneWidth > 600)
                        loaded.GroupsPaneWidth = 270;
                    if (double.IsNaN(loaded.RightPanelWidth) || loaded.RightPanelWidth < 180 || loaded.RightPanelWidth > 600)
                        loaded.RightPanelWidth = 260;
                    Current = loaded;
                }
            }
        }
        catch
        {
            // Повреждённый settings.json не должен мешать запуску: используем значения по умолчанию.
            Current = new ClientSettings();
        }
        return Current;
    }

    /// <summary>Сохранить настройки на диск и уведомить подписчиков.</summary>
    public async Task SaveAsync(ClientSettings settings, CancellationToken ct = default)
    {
        Current = settings;
        await _saveLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var dir = Path.GetDirectoryName(SettingsFilePath)!;
            Directory.CreateDirectory(dir);
            var tmp = SettingsFilePath + ".tmp";
            var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions(JsonDefaults.Options) { WriteIndented = true });
            await File.WriteAllTextAsync(tmp, json, ct).ConfigureAwait(false);
            File.Move(tmp, SettingsFilePath, overwrite: true);
        }
        finally
        {
            _saveLock.Release();
        }
        Changed?.Invoke(this, settings);
    }
}
