using System.IO;
using System.Text.Json;
using LantoChat.Client.Models;
using LantoChat.Shared;

namespace LantoChat.Client.Services;

/// <summary>
/// Хранилище состояния входа в %APPDATA%\LantoChat\auth.json.
/// Файл никогда не удаляется клиентской очисткой.
/// </summary>
public static class AuthStore
{
    private static readonly object Gate = new();

    /// <summary>Путь к auth.json.</summary>
    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "LantoChat", "auth.json");

    /// <summary>Загрузить сохранённое состояние входа (null, если файла нет или он повреждён).</summary>
    public static AuthState? Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            var state = JsonSerializer.Deserialize<AuthState>(File.ReadAllText(FilePath), JsonDefaults.Options);
            return state is not null && !string.IsNullOrEmpty(state.Token) ? state : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Атомарно сохранить состояние входа (tmp + переименование).</summary>
    public static void Save(AuthState state)
    {
        lock (Gate)
        {
            var dir = Path.GetDirectoryName(FilePath)!;
            Directory.CreateDirectory(dir);
            var tmp = FilePath + ".tmp";
            var json = JsonSerializer.Serialize(state, new JsonSerializerOptions(JsonDefaults.Options) { WriteIndented = true });
            File.WriteAllText(tmp, json);
            File.Move(tmp, FilePath, overwrite: true);
        }
    }

    /// <summary>Удалить сохранённое состояние входа (выход из учётной записи).</summary>
    public static void Clear()
    {
        lock (Gate)
        {
            try
            {
                if (File.Exists(FilePath)) File.Delete(FilePath);
            }
            catch
            {
                // Не удалось удалить — не критично, следующий вход перезапишет файл.
            }
        }
    }
}
