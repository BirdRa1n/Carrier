using System.Globalization;
using Carrier.Core.Messaging;

namespace Carrier.App.Services;

/// <summary>
/// The <c>msg_id</c> counter (PROTOCOL.md §5.4). Ids are reserved on disk in blocks before any
/// of them is used, so after a crash the counter jumps ahead instead of repeating a nonce.
/// </summary>
public sealed class MessageIdStore : IMessageIdSource
{
    private const uint BlockSize = 64;

    private readonly string _path;
    private readonly Lock _gate = new();
    private uint _next;
    private uint _reservedUntil;

    public MessageIdStore(string path)
    {
        _path = path;
        uint stored = File.Exists(_path) && uint.TryParse(File.ReadAllText(_path).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out uint value)
            ? value
            : 1;

        // Ids below the stored mark may have been used before the app closed; start after them.
        _next = Math.Max(stored, 1);
        _reservedUntil = _next;
    }

    public uint Allocate()
    {
        lock (_gate)
        {
            if (_next >= _reservedUntil)
            {
                if (_next > uint.MaxValue - BlockSize)
                {
                    throw new InvalidOperationException("The msg_id counter is exhausted; a new identity is required.");
                }

                uint reserve = _next + BlockSize;
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                AtomicFile.WriteAllText(_path, reserve.ToString(CultureInfo.InvariantCulture));
                _reservedUntil = reserve;
            }

            return _next++;
        }
    }
}
