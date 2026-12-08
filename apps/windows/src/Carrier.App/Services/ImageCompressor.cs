using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Carrier.App.Services;

/// <summary>A JPEG ready to send: re-encoded from pixels, so it carries no metadata.</summary>
public sealed record PreparedImage(byte[] Jpeg, int Width, int Height);

/// <summary>
/// Shrinks a picture to the radio budget of PROTOCOL.md §5.5: longest side at most 192 px and,
/// when possible, at most <see cref="TargetBytes"/>, lowering size and JPEG quality step by step.
/// </summary>
public static class ImageCompressor
{
    public const int TargetBytes = 3 * 1024;

    private static readonly int[] MaxSides = [192, 160, 128, 96];
    private static readonly float[] Qualities = [0.6f, 0.5f, 0.4f, 0.3f, 0.2f];

    /// <summary>Returns the first encoding that fits, or the smallest one tried.</summary>
    public static async Task<PreparedImage> PrepareAsync(IRandomAccessStream source)
    {
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(source);
        uint width = decoder.OrientedPixelWidth;
        uint height = decoder.OrientedPixelHeight;

        PreparedImage? smallest = null;
        foreach (int maxSide in MaxSides)
        {
            using SoftwareBitmap bitmap = await ScaledAsync(decoder, width, height, maxSide);
            foreach (float quality in Qualities)
            {
                byte[] jpeg = await EncodeAsync(bitmap, quality);
                var candidate = new PreparedImage(jpeg, bitmap.PixelWidth, bitmap.PixelHeight);
                if (jpeg.Length <= TargetBytes)
                {
                    return candidate;
                }

                if (smallest is null || jpeg.Length < smallest.Jpeg.Length)
                {
                    smallest = candidate;
                }
            }
        }

        return smallest!;
    }

    private static async Task<SoftwareBitmap> ScaledAsync(BitmapDecoder decoder, uint width, uint height, int maxSide)
    {
        double scale = Math.Min(1.0, (double)maxSide / Math.Max(width, height));

        // ScaledWidth/Height refer to the stored (not yet rotated) frame.
        var transform = new BitmapTransform
        {
            ScaledWidth = (uint)Math.Max(1, Math.Round(decoder.PixelWidth * scale)),
            ScaledHeight = (uint)Math.Max(1, Math.Round(decoder.PixelHeight * scale)),
            InterpolationMode = BitmapInterpolationMode.Fant,
        };

        return await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Ignore,
            transform,
            ExifOrientationMode.RespectExifOrientation,
            ColorManagementMode.ColorManageToSRgb);
    }

    private static async Task<byte[]> EncodeAsync(SoftwareBitmap bitmap, float quality)
    {
        using var output = new InMemoryRandomAccessStream();
        var options = new BitmapPropertySet
        {
            ["ImageQuality"] = new BitmapTypedValue(quality, PropertyType.Single),
        };
        BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, options);
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync();

        byte[] bytes = new byte[output.Size];
        output.Seek(0);
        using var reader = new DataReader(output.GetInputStreamAt(0));
        await reader.LoadAsync((uint)output.Size);
        reader.ReadBytes(bytes);
        return bytes;
    }
}
