using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using LantoChat.Client.Services;

namespace LantoChat.Client.ViewModels;

/// <summary>«Пилюля» реакции под сообщением: эмодзи, количество и признак «моя реакция».</summary>
public sealed partial class ReactionPillViewModel : ObservableObject
{
    public ReactionPillViewModel(long messageId, string emoji, int count, bool mine)
    {
        MessageId = messageId;
        Emoji = emoji;
        _count = count;
        _mine = mine;
        EmojiImage = EmojiImageService.Get(emoji);
    }

    /// <summary>Идентификатор сообщения, к которому относится реакция.</summary>
    public long MessageId { get; }

    /// <summary>Символ реакции.</summary>
    public string Emoji { get; }

    /// <summary>Цветной спрайт эмодзи (null, если спрайта нет — тогда показываем символ шрифтом).</summary>
    public ImageSource? EmojiImage { get; }

    /// <summary>Есть ли цветной спрайт.</summary>
    public bool HasEmojiImage => EmojiImage is not null;

    [ObservableProperty]
    private int _count;

    [ObservableProperty]
    private bool _mine;

    /// <summary>Подсказка: «Реакция 😄 — 2» (обновляется при смене языка).</summary>
    public string Tooltip => string.Format(Services.LocalizationService.T("reaction.tooltip"), Emoji, Count);

    partial void OnCountChanged(int value) => OnPropertyChanged(nameof(Tooltip));

    /// <summary>Пересчитать локализованную подсказку после смены языка.</summary>
    public void RefreshLocalization() => OnPropertyChanged(nameof(Tooltip));
}
