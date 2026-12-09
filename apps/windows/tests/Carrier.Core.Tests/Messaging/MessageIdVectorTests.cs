using System.Text.Json;
using Carrier.Core.Messaging;
using Carrier.Core.Tests.Crypto;

namespace Carrier.Core.Tests.Messaging;

/// <summary>Runs protocol/test-vectors/msg-id.json (PROTOCOL.md §5.4).</summary>
public class MessageIdVectorTests
{
    public static TheoryData<string> CaseNames(string kind) =>
        [.. Vectors.Cases("msg-id.json").Where(c => c.Text("kind") == kind).Select(c => c.Text("name"))];

    public static TheoryData<string> ComposeCases() => CaseNames("compose");

    public static TheoryData<string> AllocateCases() => CaseNames("allocate");

    public static TheoryData<string> RestoreCases() => CaseNames("restore");

    [Theory]
    [MemberData(nameof(ComposeCases))]
    public void Compose(string name)
    {
        JsonElement vector = Vectors.Case("msg-id.json", name);
        int device = vector.GetProperty("input").GetProperty("device_index").GetInt32();
        uint counter = vector.GetProperty("input").GetProperty("counter").GetUInt32();
        uint expected = vector.GetProperty("expected").GetProperty("msg_id").GetUInt32();

        Assert.Equal(expected, MessageIdRange.Compose(device, counter));
        Assert.Equal(device, MessageIdRange.DeviceIndex(expected));
        Assert.Equal(counter, MessageIdRange.Counter(expected));
    }

    [Theory]
    [MemberData(nameof(AllocateCases))]
    public void Allocate(string name)
    {
        JsonElement vector = Vectors.Case("msg-id.json", name);
        uint stored = vector.GetProperty("input").GetProperty("stored").GetUInt32();
        int count = vector.GetProperty("input").GetProperty("count").GetInt32();
        JsonElement expected = vector.GetProperty("expected");
        uint[] ids = [.. expected.GetProperty("ids").EnumerateArray().Select(e => e.GetUInt32())];

        var allocator = new MessageIdAllocator(stored, _ => { });
        Assert.Equal(expected.GetProperty("device_index").GetInt32(), allocator.DeviceIndex);

        var allocated = new List<uint>();
        for (int i = 0; i < count && !allocator.IsExhausted; i++)
        {
            allocated.Add(allocator.Allocate());
        }

        Assert.Equal(ids, allocated);
        Assert.Equal(expected.GetProperty("exhausted").GetBoolean(), allocator.IsExhausted);
        if (allocator.IsExhausted)
        {
            Assert.Throws<InvalidOperationException>(() => allocator.Allocate());
        }
    }

    [Theory]
    [MemberData(nameof(RestoreCases))]
    public void Restore(string name)
    {
        JsonElement vector = Vectors.Case("msg-id.json", name);
        uint next = vector.GetProperty("input").GetProperty("next").GetUInt32();
        JsonElement expected = vector.GetProperty("expected");

        bool fits = MessageIdRange.TryRestoreJump(next, out uint jumped);

        Assert.Equal(!expected.GetProperty("exhausted").GetBoolean(), fits);
        if (fits)
        {
            Assert.Equal(expected.GetProperty("next").GetUInt32(), jumped);
        }
    }

    [Fact]
    public void ReservationIsPersistedBeforeUseAndNeverCrossesTheRange()
    {
        var persisted = new List<uint>();
        uint start = MessageIdRange.End(0) - 10;
        var allocator = new MessageIdAllocator(start, persisted.Add);

        uint first = allocator.Allocate();

        Assert.Equal(start, first);
        Assert.Equal([MessageIdRange.End(0)], persisted);
        Assert.Equal(0, MessageIdRange.DeviceIndex(persisted[0]));
    }

    [Fact]
    public void RestoreJumpIsPersistedImmediately()
    {
        var persisted = new List<uint>();
        var allocator = new MessageIdAllocator(100, persisted.Add);

        allocator.JumpForRestore();

        Assert.Equal([100 + MessageIdRange.RestoreJump], persisted);
        Assert.Equal(100 + MessageIdRange.RestoreJump, allocator.Allocate());
    }

    [Fact]
    public void ResumingFromAReservationDoesNotRepeatIds()
    {
        uint stored = 0;
        var first = new MessageIdAllocator(stored, v => stored = v);
        uint used = first.Allocate();

        var afterCrash = new MessageIdAllocator(stored, v => stored = v);

        Assert.True(afterCrash.Allocate() > used);
    }
}
