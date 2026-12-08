namespace Carrier.Core.Protocol;

/// <summary>
/// Consistent Overhead Byte Stuffing, as used by the host link (PROTOCOL.md §3.2).
/// The encoded output never contains 0x00 and does not include the trailing delimiter.
/// </summary>
public static class Cobs
{
    /// <summary>Worst-case encoded size for <paramref name="length"/> input bytes.</summary>
    public static int MaxEncodedLength(int length) => length + (length / 254) + 1;

    public static byte[] Encode(ReadOnlySpan<byte> data)
    {
        var output = new byte[MaxEncodedLength(data.Length)];
        int written = Encode(data, output);
        return output.AsSpan(0, written).ToArray();
    }

    /// <summary>Encodes <paramref name="data"/> into <paramref name="destination"/> and returns the number of bytes written.</summary>
    public static int Encode(ReadOnlySpan<byte> data, Span<byte> destination)
    {
        if (destination.Length < MaxEncodedLength(data.Length))
        {
            throw new ArgumentException("Destination buffer is too small.", nameof(destination));
        }

        int codeIndex = 0;
        int writeIndex = 1;
        byte code = 1;

        foreach (byte value in data)
        {
            if (value == 0)
            {
                destination[codeIndex] = code;
                codeIndex = writeIndex++;
                code = 1;
                continue;
            }

            destination[writeIndex++] = value;
            code++;

            if (code == 0xFF)
            {
                destination[codeIndex] = code;
                codeIndex = writeIndex++;
                code = 1;
            }
        }

        destination[codeIndex] = code;
        return writeIndex;
    }

    /// <summary>
    /// Decodes a COBS block (without the 0x00 delimiter).
    /// Returns <c>null</c> when the input is malformed.
    /// </summary>
    public static byte[]? Decode(ReadOnlySpan<byte> encoded)
    {
        if (encoded.IsEmpty)
        {
            return null;
        }

        var output = new byte[encoded.Length];
        int readIndex = 0;
        int writeIndex = 0;

        while (readIndex < encoded.Length)
        {
            byte code = encoded[readIndex];
            if (code == 0 || readIndex + code > encoded.Length)
            {
                return null;
            }

            readIndex++;
            for (int i = 1; i < code; i++)
            {
                byte value = encoded[readIndex++];
                if (value == 0)
                {
                    return null;
                }

                output[writeIndex++] = value;
            }

            bool isLastBlock = readIndex == encoded.Length;
            if (code != 0xFF && !isLastBlock)
            {
                output[writeIndex++] = 0;
            }
        }

        return output.AsSpan(0, writeIndex).ToArray();
    }
}
