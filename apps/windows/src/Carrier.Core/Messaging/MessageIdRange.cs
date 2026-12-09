namespace Carrier.Core.Messaging;

/// <summary>
/// Per-device <c>msg_id</c> ranges (PROTOCOL.md §5.4, D-027): the top 3 bits are the device
/// index, the low 29 bits the device's own counter. Devices that share an identity never collide.
/// </summary>
public static class MessageIdRange
{
    public const int CounterBits = 29;
    public const int MaxDevices = 8;

    /// <summary>Counter value that marks a range as exhausted. Usable counters are 1 to <c>CounterLimit − 1</c>.</summary>
    public const uint CounterLimit = (1u << CounterBits) - 1;

    /// <summary>How far the counter moves forward when a backup is restored.</summary>
    public const uint RestoreJump = 1u << 24;

    private const uint CounterMask = (1u << CounterBits) - 1;

    public static uint Compose(int deviceIndex, uint counter)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(deviceIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(deviceIndex, MaxDevices);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(counter, CounterLimit);
        return (uint)deviceIndex << CounterBits | counter;
    }

    public static int DeviceIndex(uint msgId) => (int)(msgId >> CounterBits);

    public static uint Counter(uint msgId) => msgId & CounterMask;

    /// <summary>The first id the device that owns <paramref name="msgId"/> may not use.</summary>
    public static uint End(uint msgId) => Compose(DeviceIndex(msgId), CounterLimit);

    /// <summary>The counter after restoring a backup, or <c>false</c> if the jump leaves the range.</summary>
    public static bool TryRestoreJump(uint next, out uint jumped)
    {
        if (Counter(next) + RestoreJump >= CounterLimit)
        {
            jumped = 0;
            return false;
        }

        jumped = next + RestoreJump;
        return true;
    }
}

/// <summary>
/// Hands out <c>msg_id</c> values from one device's range. Ids are reserved in blocks and the end
/// of each block is persisted before any id in it is returned, so after a crash the counter jumps
/// ahead instead of repeating a nonce. The persisted value is the next id to use.
/// </summary>
public sealed class MessageIdAllocator : IMessageIdSource
{
    public const uint BlockSize = 64;

    private readonly Action<uint> _persist;
    private readonly Lock _gate = new();
    private uint _next;
    private uint _reservedUntil;

    /// <param name="stored">The persisted value, or 0 for a new identity (device 0).</param>
    /// <param name="persist">Writes the value durably; it must throw if it cannot.</param>
    public MessageIdAllocator(uint stored, Action<uint> persist)
    {
        _persist = persist;
        // Counter 0 is never used. Ids below the stored mark may have been used before the app closed.
        _next = MessageIdRange.Counter(stored) == 0 ? stored + 1 : stored;
        _reservedUntil = _next;
    }

    public int DeviceIndex
    {
        get { lock (_gate) { return MessageIdRange.DeviceIndex(_next); } }
    }

    public bool IsExhausted
    {
        get { lock (_gate) { return _next >= MessageIdRange.End(_next); } }
    }

    public uint Allocate()
    {
        lock (_gate)
        {
            uint end = MessageIdRange.End(_next);
            if (_next >= end)
            {
                throw new InvalidOperationException("This device's msg_id range is exhausted; a new device index or identity is required.");
            }

            if (_next >= _reservedUntil)
            {
                uint reserve = Math.Min(_next + BlockSize, end);
                _persist(reserve);
                _reservedUntil = reserve;
            }

            return _next++;
        }
    }

    /// <summary>Moves the counter forward after a backup is restored (PROTOCOL.md §5.4) and persists it.</summary>
    public void JumpForRestore()
    {
        lock (_gate)
        {
            if (!MessageIdRange.TryRestoreJump(_next, out uint jumped))
            {
                throw new InvalidOperationException("Restoring would leave this device's msg_id range; a new device index or identity is required.");
            }

            _persist(jumped);
            _next = jumped;
            _reservedUntil = jumped;
        }
    }
}
