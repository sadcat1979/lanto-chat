using LantoChat.Server.Models;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace LantoChat.Server.Services;

/// <summary>Загрузка и первичное создание config.yaml.</summary>
public static class ConfigLoader
{
    private static IDeserializer CreateDeserializer() =>
        new DeserializerBuilder()
            .WithNamingConvention(UnderscoredNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();

    private static ISerializer CreateSerializer() =>
        new SerializerBuilder()
            .WithNamingConvention(UnderscoredNamingConvention.Instance)
            .Build();

    /// <summary>
    /// Загрузить конфиг из файла. Если файла нет — создать его с настройками по умолчанию.
    /// </summary>
    public static ServerConfig LoadOrCreate(string path)
    {
        if (!File.Exists(path))
        {
            var defaults = new ServerConfig();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(path, CreateSerializer().Serialize(defaults));
            return defaults;
        }

        var yaml = File.ReadAllText(path);
        var config = CreateDeserializer().Deserialize<ServerConfig>(yaml) ?? new ServerConfig();

        // Защита от некорректных значений в ручном конфиге.
        if (config.Server.Port is < 1 or > 65535) config.Server.Port = 7800;
        if (config.Auth.BcryptWorkFactor is < 4 or > 16) config.Auth.BcryptWorkFactor = 11;
        if (config.Presence.HeartbeatIntervalSeconds <= 0) config.Presence.HeartbeatIntervalSeconds = 15;
        if (config.Presence.AwayAfterSeconds <= 0) config.Presence.AwayAfterSeconds = 60;
        if (config.ClientCleanup.RetentionDays is <= 0 or > 3650) config.ClientCleanup.RetentionDays = 30;
        // Для серверной очистки 0 — допустимое значение: данные не удаляются автоматически.
        if (config.Cleanup.RetentionDays < 0 || config.Cleanup.RetentionDays > 3650) config.Cleanup.RetentionDays = 90;
        return config;
    }

    /// <summary>Сохранить конфиг обратно в YAML (используется админ-панелью при изменении настроек).</summary>
    public static void Save(string path, ServerConfig config)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, CreateSerializer().Serialize(config));
    }
}
