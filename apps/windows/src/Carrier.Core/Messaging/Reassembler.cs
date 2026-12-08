namespace Carrier.Core.Messaging;

internal enum FragmentOutcome
{
    /// <summary>This fragment completed the message.</summary>
    Completed,

    /// <summary>Stored; other fragments are still missing.</summary>
    Partial,

    /// <summary>The message was already complete (a retransmission).</summary>
    Duplicate,

    /// <summary>Inconsistent fragment fields; dropped.</summary>
    Invalid,
}

/// <summary>
/// Puts decrypted fragments back together per <c>(src, msg_id)</c> (PROTOCOL.md §5.5). Completed
/// messages are remembered for a while so retransmissions are recognised and not shown twice.
/// Not thread-safe; the caller synchronises.
/// </summary>
internal sealed class Reassembler
{
    public static readonly TimeSpan Retention = TimeSpan.FromMinutes(10);

    private readonly Dictionary<(uint Source, uint MessageId), Entry> _entries = [];

    public FragmentOutcome Add(uint source, uint messageId, int index, int count, byte[] plaintext, DateTimeOffset now, out Entry entry)
    {
        Purge(now);

        if (!_entries.TryGetValue((source, messageId), out Entry? existing))
        {
            existing = new Entry(source, messageId, count);
            _entries[(source, messageId)] = existing;
        }

        entry = existing;
        entry.LastSeen = now;

        if (entry.IsComplete)
        {
            return FragmentOutcome.Duplicate;
        }

        if (count != entry.Count || index < 0 || index >= count)
        {
            return FragmentOutcome.Invalid;
        }

        entry.Store(index, plaintext);
        return entry.IsComplete ? FragmentOutcome.Completed : FragmentOutcome.Partial;
    }

    /// <summary>Version of a pending message, or -1 when there is none yet.</summary>
    public int VersionOf(uint source, uint messageId) =>
        _entries.TryGetValue((source, messageId), out Entry? entry) ? entry.Version : -1;

    private void Purge(DateTimeOffset now)
    {
        foreach ((uint, uint) key in _entries.Where(e => now - e.Value.LastSeen > Retention).Select(e => e.Key).ToList())
        {
            _entries.Remove(key);
        }
    }

    internal sealed class Entry(uint source, uint messageId, int count)
    {
        private byte[]?[]? _parts = new byte[]?[count];
        private int _received;

        public uint Source { get; } = source;

        public uint MessageId { get; } = messageId;

        public int Count { get; } = count;

        public DateTimeOffset LastSeen { get; set; }

        /// <summary>When this message was last confirmed, to space out repeated ACKs.</summary>
        public DateTimeOffset? LastAckAt { get; set; }

        public bool IsComplete => _parts is null;

        public int ReceivedCount => _parts is null ? Count : _received;

        /// <summary>The reassembled plaintext, available once the message completes.</summary>
        public byte[]? Content { get; private set; }

        /// <summary>Bumped on every new fragment; lets a pending partial ACK notice newer activity.</summary>
        public int Version { get; private set; }

        public bool[] ReceivedMap() => _parts is null
            ? Enumerable.Repeat(true, Count).ToArray()
            : _parts.Select(p => p is not null).ToArray();

        public void Store(int index, byte[] plaintext)
        {
            if (_parts is null || _parts[index] is not null)
            {
                return;
            }

            _parts[index] = plaintext;
            _received++;
            Version++;

            if (_received == Count)
            {
                Content = _parts.SelectMany(p => p!).ToArray();
                _parts = null;
            }
        }
    }
}
