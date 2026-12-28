using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LantoChat.Client.Services;

/// <summary>Подготовка фото-аватара: уменьшение до 128 px по большей стороне и декодирование для WPF.</summary>
public static class AvatarImageService
{
    /// <summary>Прочитать изображение с диска, уменьшить и вернуть PNG-байты.</summary>
    public static byte[] LoadPhotoAsPng(string path, int maxDimension = 128)
    {
        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];
        var largest = Math.Max(frame.PixelWidth, frame.PixelHeight);
        var scale = largest > maxDimension ? maxDimension / (double)largest : 1.0;
        BitmapSource result = scale < 1.0
            ? new TransformedBitmap(frame, new ScaleTransform(scale, scale))
            : frame;

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(result));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }

    /// <summary>Декодировать байты фото-аватара в замороженный BitmapImage.</summary>
    public static ImageSource? ImageFromBytes(byte[] bytes)
    {
        if (bytes.Length == 0) return null;
        try
        {
            using var stream = new MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }
}
