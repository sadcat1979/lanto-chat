using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using LantoChat.Client.Services;

namespace LantoChat.Client.Helpers;

/// <summary>
/// Прикреплённое свойство EmojiText.Text для TextBlock: выводит текст, заменяя эмодзи
/// на цветные спрайты Twemoji (InlineUIContainer с Image). Обычный текст остаётся текстом
/// (переносится по словам). Если спрайт для символа не найден — символ рисуется шрифтом.
/// </summary>
public static class EmojiText
{
    /// <summary>Размер эмодзи в тексте сообщения, px.</summary>
    public const double DefaultSize = 18;

    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(EmojiText),
        new PropertyMetadata(null, OnTextChanged));

    public static void SetText(DependencyObject element, string? value) => element.SetValue(TextProperty, value);

    public static string? GetText(DependencyObject element) => (string?)element.GetValue(TextProperty);

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock block) return;
        BuildInlines(block, e.NewValue as string);
    }

    /// <summary>Построить содержимое TextBlock: текстовые фрагменты + цветные эмодзи.</summary>
    public static void BuildInlines(TextBlock block, string? text)
    {
        block.Inlines.Clear();
        if (string.IsNullOrEmpty(text)) return;

        foreach (var (segment, isEmoji) in EmojiImageService.SplitByEmoji(text))
        {
            if (!isEmoji)
            {
                block.Inlines.Add(new Run(segment));
                continue;
            }

            var image = EmojiImageService.Get(segment);
            if (image is null)
            {
                // Спрайта нет — оставляем символ (шрифт Segoe UI Emoji из стиля TextBlock).
                block.Inlines.Add(new Run(segment));
                continue;
            }

            var control = new Image
            {
                Source = image,
                Width = DefaultSize,
                Height = DefaultSize,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center
            };
            var container = new InlineUIContainer(control)
            {
                BaselineAlignment = BaselineAlignment.Center
            };
            block.Inlines.Add(container);
        }
    }
}
