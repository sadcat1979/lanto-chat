using LantoChat.Server.Storage;

namespace LantoChat.Server.Services;

/// <summary>
/// Настройка системных оповещений в общем чате: сообщения о подключении пользователя
/// и его переходе в оффлайн. По умолчанию включена; хранится в server_settings.
/// </summary>
public sealed class GeneralNotificationSettings
{
    public const string SettingKey = "general_presence_notifications";

    private readonly ServerSettingsRepository _settings;

    public GeneralNotificationSettings(ServerSettingsRepository settings) => _settings = settings;

    /// <summary>Включены ли оповещения (при отсутствии значения — да, по умолчанию).</summary>
    public async Task<bool> IsEnabledAsync(CancellationToken ct = default)
    {
        var raw = await _settings.GetAsync(SettingKey, ct).ConfigureAwait(false);
        return !bool.TryParse(raw, out var value) || value;
    }

    /// <summary>Сохранить переключатель оповещений.</summary>
    public Task SetEnabledAsync(bool enabled, CancellationToken ct = default) =>
        _settings.SetAsync(SettingKey, enabled ? "true" : "false", ct);
}
