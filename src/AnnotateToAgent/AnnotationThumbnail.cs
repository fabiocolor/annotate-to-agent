using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AnnotateToAgent;

internal static class AnnotationThumbnail
{
    internal static string Create(Export export)
    {
        using var file = File.OpenRead(Path.Combine(export.Folder, export.Png));
        var image = BitmapFrame.Create(file, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var longest = Math.Max(image.PixelWidth, image.PixelHeight);
        for (var edge = Math.Min(longest, 900); ; edge = Math.Max(1, edge * 3 / 4))
        {
            var scale = edge / (double)longest;
            var width = Math.Max(1, (int)Math.Round(image.PixelWidth * scale));
            var height = Math.Max(1, (int)Math.Round(image.PixelHeight * scale));
            var frame = scale < 1 ? new TransformedBitmap(image,
                new ScaleTransform(width / (double)image.PixelWidth, height / (double)image.PixelHeight)) : (BitmapSource)image;
            var encoder = new JpegBitmapEncoder { QualityLevel = 76 };
            encoder.Frames.Add(BitmapFrame.Create(frame));
            using var jpeg = new MemoryStream();
            encoder.Save(jpeg);
            if (jpeg.Length <= 48_000)
            {
                var dataUrl = "data:image/jpeg;base64," + Convert.ToBase64String(jpeg.ToArray());
                if (JsonEncodedText.Encode(dataUrl).EncodedUtf8Bytes.Length <= 75_000)
                    return dataUrl;
            }
            if (edge == 1)
                throw new DeliveryException("Could not fit the annotation thumbnail in the webhook payload.");
        }
    }
}
