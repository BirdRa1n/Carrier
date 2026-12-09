using System.Globalization;
using Carrier.Core.Messaging;

namespace Carrier.App.Services;

/// <summary>
/// The <c>msg_id</c> counter (PROTOCOL.md §5.4), persisted as the next id to use. The range and
/// block reservation rules live in <see cref="MessageIdAllocator"/>.
/// </summary>
public sealed class MessageIdStore : IMessageIdSource
{
    private readonly MessageIdAllocator _allocator;

    public MessageIdStore(string path)
    {
        uint stored = File.Exists(path) && uint.TryParse(File.ReadAllText(path).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out uint value)
            ? value
            : 0;

        _allocator = new MessageIdAllocator(stored, next =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            AtomicFile.WriteAllText(path, next.ToString(CultureInfo.InvariantCulture));
        });
    }

    public uint Allocate() => _allocator.Allocate();
}
