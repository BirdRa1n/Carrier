using System.Buffers.Binary;
using Carrier.Core.Messaging.Erasure;

namespace Carrier.Core.Messaging;

/// <summary>
/// Decrypted content of a STREAM packet (PROTOCOL.md §5.7): <c>stream_id u32</c>, <c>layer u8</c>
/// (low nibble = index, high nibble = layer count − 1), <c>esi u8</c>, <c>layer_len u16</c> and a
/// 214-byte symbol, always 222 bytes.
/// </summary>
public sealed record StreamSymbol(uint StreamId, int Layer, int LayerCount, int Esi, int LayerLength, byte[] Symbol)
{
    public const int HeaderLength = 8;

    public const int Length = HeaderLength + CauchyCode.SymbolSize;

    /// <summary>At most 16 layers fit in a nibble.</summary>
    public const int MaxLayers = 16;

    public byte[] Encode()
    {
        if (Layer < 0 || Layer >= LayerCount || LayerCount > MaxLayers || Esi is < 0 or > 255
            || LayerLength is <= 0 or > CauchyCode.MaxLayerLength || Symbol.Length != CauchyCode.SymbolSize)
        {
            throw new InvalidOperationException("Invalid STREAM symbol.");
        }

        byte[] bytes = new byte[Length];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, StreamId);
        bytes[4] = (byte)(((LayerCount - 1) << 4) | Layer);
        bytes[5] = (byte)Esi;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), (ushort)LayerLength);
        Symbol.CopyTo(bytes, HeaderLength);
        return bytes;
    }

    public static StreamSymbol? TryDecode(ReadOnlySpan<byte> plaintext)
    {
        if (plaintext.Length != Length)
        {
            return null;
        }

        int layer = plaintext[4] & 0x0F;
        int count = (plaintext[4] >> 4) + 1;
        int layerLength = BinaryPrimitives.ReadUInt16LittleEndian(plaintext[6..]);
        if (layer >= count || layerLength is 0 or > CauchyCode.MaxLayerLength)
        {
            return null;
        }

        return new StreamSymbol(
            BinaryPrimitives.ReadUInt32LittleEndian(plaintext),
            layer,
            count,
            plaintext[5],
            layerLength,
            plaintext[HeaderLength..].ToArray());
    }
}
