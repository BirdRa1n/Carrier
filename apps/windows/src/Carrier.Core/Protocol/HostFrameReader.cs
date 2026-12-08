namespace Carrier.Core.Protocol;

/// <summary>A frame (or a framing error) produced by <see cref="HostFrameReader"/>.</summary>
public readonly record struct HostFrameReadResult(HostFrameError Error, HostFrame? Frame);

/// <summary>
/// Reassembles host-link frames from a byte stream that may arrive in arbitrary chunks
/// (serial reads, BLE notifications). Frames are delimited by 0x00 (PROTOCOL.md §3.2).
/// Garbage such as boot messages simply yields framing errors and is otherwise ignored.
/// </summary>
public sealed class HostFrameReader
{
    // A valid frame never encodes to more than this; anything longer is discarded.
    private static readonly int MaxEncodedLength = Cobs.MaxEncodedLength(HostFrame.MaxDecodedLength);

    private readonly byte[] _buffer = new byte[MaxEncodedLength];
    private int _length;
    private bool _overflowed;

    public List<HostFrameReadResult> Feed(ReadOnlySpan<byte> data)
    {
        var results = new List<HostFrameReadResult>();

        foreach (byte value in data)
        {
            if (value == HostFrame.Delimiter)
            {
                if (_overflowed)
                {
                    results.Add(new HostFrameReadResult(HostFrameError.TooLong, null));
                }
                else if (_length > 0)
                {
                    HostFrameError error = HostFrame.TryDecode(_buffer.AsSpan(0, _length), out HostFrame? frame);
                    results.Add(new HostFrameReadResult(error, frame));
                }

                _length = 0;
                _overflowed = false;
                continue;
            }

            if (_length == _buffer.Length)
            {
                _overflowed = true;
                continue;
            }

            _buffer[_length++] = value;
        }

        return results;
    }

    public void Reset()
    {
        _length = 0;
        _overflowed = false;
    }
}
