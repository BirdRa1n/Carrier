using Carrier.Core.Messaging;
using Carrier.Core.Messaging.Erasure;
using ImageMagick;

namespace Carrier.App.Services;

/// <summary>How a photo goes over the radio (docs/DECISIONS.md D-014, D-015).</summary>
public enum PhotoQuality
{
    /// <summary>Small JPEG in one DATA message, confirmed fragment by fragment (§5.5).</summary>
    Guaranteed,

    /// <summary>AVIF preview plus a 1280 px layer, as a STREAM (§5.7).</summary>
    Hd,

    /// <summary>AVIF preview plus a 1920 px layer, as a STREAM (§5.7).</summary>
    FullHd,
}

/// <summary>An encoded layer of a photo: what the receiver gets, already without metadata.</summary>
public sealed record PhotoLayer(ImageContent Image, double Repair);

/// <summary>
/// Encodes the AVIF layers of a STREAM photo with Magick.NET (libheif + aom). Each layer is
/// re-encoded from pixels, so EXIF, GPS and file names never leave the computer.
/// </summary>
public static class PhotoEncoder
{
    /// <summary>Preview layer: longest side and budget of the encoded file.</summary>
    public const int PreviewSide = 320;
    public const int PreviewBytes = 2 * 1024;

    /// <summary>Repair symbols per source symbol (PROTOCOL.md §5.7, recommendation for v0).</summary>
    public const double PreviewRepair = 0.5;
    public const double LayerRepair = 0.25;

    public static (int Side, int Bytes) Budget(PhotoQuality quality) => quality switch
    {
        PhotoQuality.Hd => (1280, 17 * 1024),
        PhotoQuality.FullHd => (1920, 31 * 1024),
        _ => throw new ArgumentOutOfRangeException(nameof(quality)),
    };

    /// <summary>Radio packets of a STREAM photo, repair symbols included, from the layer budgets.</summary>
    public static int EstimatePackets(PhotoQuality quality)
    {
        (_, int bytes) = Budget(quality);
        return Packets(PreviewBytes, PreviewRepair) + Packets(bytes, LayerRepair);
    }

    public static int Packets(int layerBytes, double repair)
    {
        int k = CauchyCode.SourceCount(layerBytes + 1 + ImageContent.HeaderLength);
        return k + (int)Math.Ceiling(k * repair);
    }

    /// <summary>Preview and full layer of <paramref name="file"/>. CPU-bound: call off the UI thread.</summary>
    public static IReadOnlyList<PhotoLayer> Encode(byte[] file, PhotoQuality quality)
    {
        (int side, int bytes) = Budget(quality);
        using var source = new MagickImage(file);
        source.AutoOrient();
        source.Strip();
        source.ColorSpace = ColorSpace.sRGB;

        return
        [
            new PhotoLayer(Fit(source, PreviewSide, PreviewBytes), PreviewRepair),
            new PhotoLayer(Fit(source, side, bytes), LayerRepair),
        ];
    }

    /// <summary>Decodes a received AVIF into a JPEG the UI can show.</summary>
    public static byte[] ToDisplayJpeg(byte[] avif)
    {
        // Received bytes are untrusted: read them only as AVIF, never letting ImageMagick guess
        // the format, and refuse absurd dimensions before decoding.
        var settings = new MagickReadSettings { Format = MagickFormat.Avif };
        var probe = new MagickImageInfo(avif, settings);
        if (probe.Width > ImageContent.MaxDimension || probe.Height > ImageContent.MaxDimension)
        {
            throw new MagickCorruptImageErrorException("Image too large.");
        }

        using var image = new MagickImage(avif, settings);
        image.Format = MagickFormat.Jpeg;
        image.Quality = 92;
        return image.ToByteArray();
    }

    /// <summary>Best AVIF quality whose file fits <paramref name="budget"/> (bisection).</summary>
    private static ImageContent Fit(MagickImage source, int maxSide, int budget)
    {
        using var scaled = (MagickImage)source.Clone();
        if (Math.Max(scaled.Width, scaled.Height) > maxSide)
        {
            scaled.Resize(new MagickGeometry((uint)maxSide, (uint)maxSide));
        }

        byte[]? best = null;
        uint lo = 1, hi = 90;
        while (lo <= hi)
        {
            uint quality = (lo + hi) / 2;
            byte[] data = Encode(scaled, quality);
            if (data.Length <= budget)
            {
                best = data;
                lo = quality + 1;
            }
            else
            {
                hi = quality - 1;
            }
        }

        best ??= Encode(scaled, 1);
        return new ImageContent(ImageMime.Avif, (int)scaled.Width, (int)scaled.Height, best);
    }

    private static byte[] Encode(MagickImage image, uint quality)
    {
        using var copy = (MagickImage)image.Clone();
        copy.Format = MagickFormat.Avif;
        copy.Quality = quality;
        copy.Settings.SetDefine(MagickFormat.Heic, "speed", "7");
        return copy.ToByteArray();
    }
}
