using System.Collections.Concurrent;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LantoChat.Client.Services;

/// <summary>
/// Цветные эмодзи: спрайты Twemoji (PNG 72×72) встроены в сборку как ресурсы
/// Assets/Emoji/{codepoint}-{codepoint}.png. Сервис по символу эмодзи находит файл,
/// загружает и кэширует BitmapImage (замороженный, потокобезопасный).
/// Если спрайт не найден, возвращается null — вызывающий код покажет символ шрифтом.
/// </summary>
public static class EmojiImageService
{
    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new();

    /// <summary>Получить цветной спрайт эмодзи или null, если для него нет картинки.</summary>
    public static ImageSource? Get(string? emoji)
    {
        if (string.IsNullOrEmpty(emoji)) return null;
        return Cache.GetOrAdd(emoji, Load);
    }

    /// <summary>Есть ли цветной спрайт для эмодзи.</summary>
    public static bool Has(string? emoji) => Get(emoji) is not null;

    private static ImageSource? Load(string emoji)
    {
        try
        {
            var name = BuildFileName(emoji);
            var uri = new Uri($"pack://application:,,,/LantoChat.Client;component/Assets/Emoji/{name}.png", UriKind.Absolute);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = uri;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            // Спрайта нет — вызывающий код отрисует символ шрифтом.
            return null;
        }
    }

    /// <summary>
    /// Имя файла Twemoji: кодовые точки через дефис, селектор вариации FE0F отбрасывается.
    /// Например, «❤️» (2764 FE0F) → «2764», «😄» (1F604) → «1f604».
    /// </summary>
    public static string BuildFileName(string emoji)
    {
        var sb = new StringBuilder();
        foreach (var rune in emoji.EnumerateRunes())
        {
            if (rune.Value == 0xFE0F) continue;
            if (sb.Length > 0) sb.Append('-');
            sb.Append(rune.Value.ToString("x"));
        }
        return sb.ToString();
    }

    /// <summary>
    /// Разбить текст на сегменты «обычный текст / эмодзи»: возвращает пары (текст, является ли эмодзи).
    /// Используется для рендера сообщений с цветными эмодзи внутри текста.
    /// </summary>
    public static List<(string Text, bool IsEmoji)> SplitByEmoji(string? text)
    {
        var result = new List<(string, bool)>();
        if (string.IsNullOrEmpty(text)) return result;

        var plain = new StringBuilder();
        var i = 0;
        while (i < text.Length)
        {
            var length = EmojiSequenceLength(text, i);
            if (length > 0)
            {
                if (plain.Length > 0)
                {
                    result.Add((plain.ToString(), false));
                    plain.Clear();
                }
                result.Add((text.Substring(i, length), true));
                i += length;
            }
            else
            {
                plain.Append(text[i]);
                i++;
            }
        }
        if (plain.Length > 0) result.Add((plain.ToString(), false));
        return result;
    }

    /// <summary>
    /// Длина эмодзи-последовательности, начинающейся с позиции index (0 — не эмодзи).
    /// Учитываются базовый символ, селектор FE0F, модификаторы тона кожи и склейки ZWJ.
    /// </summary>
    private static int EmojiSequenceLength(string text, int index)
    {
        if (!TryEmojiAt(text, index, out var length)) return 0;

        // Склейка ZWJ (200D): эмодзи + ZWJ + следующий эмодзи считаются одним символом.
        while (index + length < text.Length && text[index + length] == '\u200D')
        {
            if (!TryEmojiAt(text, index + length + 1, out var next)) break;
            length += 1 + next;
        }
        return length;
    }

    private static bool TryEmojiAt(string text, int index, out int length)
    {
        length = 0;
        if (index < 0 || index >= text.Length) return false;

        if (!Rune.TryGetRuneAt(text, index, out var rune)) return false;
        var value = rune.Value;
        // Основной диапазон эмодзи (без селектора вариации FE0F и модификаторов тона).
        if (!IsEmojiBase(value)) return false;

        length = rune.Utf16SequenceLength;
        var pos = index + length;

        // Селектор вариации FE0F.
        if (pos < text.Length && text[pos] == '\uFE0F')
        {
            length++;
            pos++;
        }
        // Модификатор тона кожи (1F3FB..1F3FF).
        if (pos < text.Length && Rune.TryGetRuneAt(text, pos, out var modifier) &&
            modifier.Value is >= 0x1F3FB and <= 0x1F3FF)
        {
            length += modifier.Utf16SequenceLength;
        }
        return true;
    }

    private static bool IsEmojiBase(int value) => value is
        (>= 0x1F300 and <= 0x1FAFF) or   // пиктограммы, транспорт, символы, флаги (1F1E6..1F1FF)
        (>= 0x2600 and <= 0x27BF) or     // разное, dingbats
        (>= 0x2300 and <= 0x23FF) or     // часы, управление
        (>= 0x2B00 and <= 0x2BFF) or     // стрелки, звёзды
        0x00A9 or 0x00AE or 0x203C or 0x2049 or 0x2122 or 0x2139 or
        0x3030 or 0x303D or 0x3297 or 0x3299;
}
