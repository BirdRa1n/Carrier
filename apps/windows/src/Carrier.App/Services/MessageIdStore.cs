using System.Globalization;
using Carrier.Core.Messaging;

namespace Carrier.App.Services;

/// <summary>
/// The <c>msg_id</c> counter (PROTOCOL.md §5.4), persisted as the next id to use. The range and
/// block reservation rules live in <see cref="MessageIdAllocator"/>.
/// </summary>
public sealed class MessageIdStore : IMessageIdSource
{
    private readonly string _path;
    private MessageIdAllocator _allocator;

    public MessageIdStore(string path)
    {
        _path = path;
        uint stored = File.Exists(path) && uint.TryParse(File.ReadAllText(path).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out uint value)
            ? value
            : 0;

        _allocator = new MessageIdAllocator(stored, Persist);
    }

    /// <summary>This device's index: the top 3 bits of its <c>msg_id</c> range.</summary>
    public int DeviceIndex => _allocator.DeviceIndex;

    public uint Allocate() => _allocator.Allocate();

    /// <summary>
    /// Starts the range a linked device was given (PROTOCOL.md §7.4). Only for a profile that has
    /// no identity yet, so no id of this identity was ever sent from here.
    /// </summary>
    public void StartRange(int deviceIndex)
    {
        uint first = MessageIdRange.Compose(deviceIndex, 0);
        Persist(first);
        _allocator = new MessageIdAllocator(first, Persist);
    }

    private void Persist(uint next)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        AtomicFile.WriteAllText(_path, next.ToString(CultureInfo.InvariantCulture));
    }
}
