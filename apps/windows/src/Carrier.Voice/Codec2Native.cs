using System.Runtime.InteropServices;

namespace Carrier.Voice;

/// <summary>The few Codec 2 functions the app needs, from codec2.dll (native/codec2).</summary>
internal static unsafe partial class Codec2Native
{
    private const string Library = "codec2";

    [LibraryImport(Library, EntryPoint = "codec2_create")]
    public static partial nint Create(int mode);

    [LibraryImport(Library, EntryPoint = "codec2_destroy")]
    public static partial void Destroy(nint codec);

    [LibraryImport(Library, EntryPoint = "codec2_encode")]
    public static partial void Encode(nint codec, byte* bytes, short* speech);

    [LibraryImport(Library, EntryPoint = "codec2_decode")]
    public static partial void Decode(nint codec, short* speech, byte* bytes);

    [LibraryImport(Library, EntryPoint = "codec2_samples_per_frame")]
    public static partial int SamplesPerFrame(nint codec);

    [LibraryImport(Library, EntryPoint = "codec2_bits_per_frame")]
    public static partial int BitsPerFrame(nint codec);

    [LibraryImport(Library, EntryPoint = "codec2_bytes_per_frame")]
    public static partial int BytesPerFrame(nint codec);
}
