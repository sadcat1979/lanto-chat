using System.ComponentModel;
using System.Globalization;
using System.Resources;

namespace LantoChat.Client.Services;

/// <summary>
/// Сервис локализации интерфейса.
/// Все строки UI берутся из Resources/Strings.*.resx (ru/en).
/// Переключение языка происходит без перезапуска: XAML привязан к индексатору этого сервиса.
/// </summary>
public sealed class LocalizationService : INotifyPropertyChanged
{
    /// <summary>Менеджер ресурсов нейтральной (русской) сборки Strings.</summary>
    private static readonly ResourceManager ResourceManager =
        new("LantoChat.Client.Resources.Strings", typeof(LocalizationService).Assembly);

    private static readonly Lazy<LocalizationService> LazyInstance = new(() => new LocalizationService());

    /// <summary>Единственный экземпляр сервиса локализации.</summary>
    public static LocalizationService Instance => LazyInstance.Value;

    private string _currentLanguage = "ru";
    private CultureInfo _currentCulture = CultureInfo.GetCultureInfo("ru");

    private LocalizationService() { }

    /// <summary>Текущий язык интерфейса: "ru" или "en".</summary>
    public string CurrentLanguage => _currentLanguage;

    /// <summary>Текущая культура для форматирования дат и чисел.</summary>
    public CultureInfo CurrentCulture => _currentCulture;

    /// <summary>Уведомление об изменении значения по ключу (для XAML-привязок).</summary>
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Событие смены языка (для кода, обновляющего не-XAML данные).</summary>
    public event EventHandler? LanguageChanged;

    /// <summary>Получить локализованную строку по ключу. При отсутствии ключа возвращается сам ключ.</summary>
    public string this[string key] => Get(key);

    /// <summary>Получить локализованную строку по ключу.</summary>
    public string Get(string key)
    {
        if (string.IsNullOrEmpty(key)) return string.Empty;
        return ResourceManager.GetString(key, _currentCulture) ?? key;
    }

    /// <summary>Получить локализованную строку с форматированием (string.Format с текущей культурой).</summary>
    public string Format(string key, params object?[] args)
    {
        var template = Get(key);
        try
        {
            return string.Format(_currentCulture, template, args);
        }
        catch (FormatException)
        {
            return template;
        }
    }

    /// <summary>Локализовать ключ ошибки API (ErrorKeys, например "auth.invalid_credentials").</summary>
    public string Error(string? errorKey)
    {
        if (string.IsNullOrEmpty(errorKey)) return string.Empty;
        var text = ResourceManager.GetString("error." + errorKey, _currentCulture);
        return text ?? errorKey;
    }

    /// <summary>Статический помощник для кода: локализовать ключ ошибки API.</summary>
    public static string TE(string? errorKey) => Instance.Error(errorKey);

    /// <summary>Статический помощник для кода: локализовать ключ в текущем языке.</summary>
    public static string T(string key) => Instance.Get(key);

    /// <summary>Статический помощник для кода: локализовать и отформатировать строку.</summary>
    public static string T(string key, params object?[] args) => Instance.Format(key, args);

    /// <summary>
    /// Выбор языка при старте: настройка пользователя ("ru"/"en") → язык ОС → fallback "ru".
    /// Значение "auto" или некорректное значение означает «взять язык ОС».
    /// </summary>
    public static string ResolveLanguage(string? setting)
    {
        if (string.Equals(setting, "ru", StringComparison.OrdinalIgnoreCase)) return "ru";
        if (string.Equals(setting, "en", StringComparison.OrdinalIgnoreCase)) return "en";

        // Определяем язык ОС: сначала предпочтительный язык интерфейса, затем язык установленной ОС.
        var osLang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        if (string.IsNullOrEmpty(osLang)) osLang = CultureInfo.InstalledUICulture.TwoLetterISOLanguageName;
        if (string.Equals(osLang, "en", StringComparison.OrdinalIgnoreCase)) return "en";
        if (string.Equals(osLang, "ru", StringComparison.OrdinalIgnoreCase)) return "ru";

        // Любой другой язык ОС → русский (fallback).
        return "ru";
    }

    /// <summary>Применить язык из настройки (с учётом "auto").</summary>
    public void ApplySetting(string? setting)
    {
        SetLanguage(ResolveLanguage(setting), force: true);
    }

    /// <summary>Переключить язык интерфейса без перезапуска.</summary>
    public void SetLanguage(string language, bool force = false)
    {
        var normalized = string.Equals(language, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "ru";
        if (!force && normalized == _currentLanguage) return;

        _currentLanguage = normalized;
        _currentCulture = CultureInfo.GetCultureInfo(normalized);

        // Культура потоков — чтобы даты/числа в WPF-привязках форматировались на выбранном языке.
        CultureInfo.DefaultThreadCurrentCulture = _currentCulture;
        CultureInfo.DefaultThreadCurrentUICulture = _currentCulture;

        // "Item[]" уведомляет WPF об обновлении всех привязок к индексатору this[key].
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentLanguage)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentCulture)));
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }
}
