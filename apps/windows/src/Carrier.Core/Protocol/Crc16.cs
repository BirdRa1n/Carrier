namespace Carrier.Core.Protocol;

/// <summary>
/// CRC-16/CCITT-FALSE: poly 0x1021, init 0xFFFF, no reflection, xorout 0x0000 (PROTOCOL.md §3.2).
/// </summary>
public static class Crc16
{
    public const ushort InitialValue = 0xFFFF;

    public static ushort Compute(ReadOnlySpan<byte> data) => Update(InitialValue, data);

    public static ushort Update(ushort crc, ReadOnlySpan<byte> data)
    {
        foreach (byte value in data)
        {
            crc ^= (ushort)(value << 8);
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 0x8000) != 0
                    ? (ushort)((crc << 1) ^ 0x1021)
                    : (ushort)(crc << 1);
            }
        }

        return crc;
    }
}
