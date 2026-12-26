namespace LantoChat.Server.Models;

/// <summary>Путь к файлу config.yaml (нужен сервисам, сохраняющим изменения настроек из админ-панели).</summary>
public sealed record ConfigFileRef(string Path);
