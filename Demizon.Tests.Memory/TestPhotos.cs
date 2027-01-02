using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;

namespace Demizon.Tests.Memory;

/// <summary>Velké fotky vyrobené za běhu, aby v repu nebyly binární soubory.</summary>
internal static class TestPhotos
{
    /// <summary>Jako z mobilu: barevné vzorkování 4:2:0 a šum, aby soubor měl velikost skutečné fotky.</summary>
    public static void SaveJpeg(string path, int width, int height, int noise)
    {
        using var image = Gradient(width, height, noise);
        image.SaveAsJpeg(path, new JpegEncoder { Quality = 90, ColorType = JpegEncodingColor.YCbCrRatio420 });
    }

    /// <summary>Bez šumu: PNG se šumem by neprošel limitem na velikost souboru.</summary>
    public static void SavePng(string path, int width, int height)
    {
        using var image = Gradient(width, height, noise: 0);
        image.SaveAsPng(path, new PngEncoder { CompressionLevel = PngCompressionLevel.BestSpeed });
    }

    private static Image<Rgb24> Gradient(int width, int height, int noise)
    {
        var random = new Random(1);
        var image = new Image<Rgb24>(width, height);
        image.ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                var row = rows.GetRowSpan(y);
                for (var x = 0; x < row.Length; x++)
                {
                    var offset = noise == 0 ? 0 : random.Next(noise);
                    row[x] = new Rgb24(
                        (byte)Math.Min(255, x * 200 / width + offset),
                        (byte)Math.Min(255, y * 200 / height + offset),
                        (byte)Math.Min(255, (x / 16 + y / 16) % 200 + offset));
                }
            }
        });
        return image;
    }
}
