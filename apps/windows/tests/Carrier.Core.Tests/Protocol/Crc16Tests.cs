using System.Text;
using Carrier.Core.Protocol;

namespace Carrier.Core.Tests.Protocol;

public class Crc16Tests
{
    [Fact]
    public void Matches_ccitt_false_check_value()
    {
        Assert.Equal(0x29B1, Crc16.Compute(Encoding.ASCII.GetBytes("123456789")));
    }

    [Fact]
    public void Empty_input_returns_initial_value()
    {
        Assert.Equal(Crc16.InitialValue, Crc16.Compute([]));
    }

    [Fact]
    public void Incremental_update_matches_single_pass()
    {
        byte[] data = Encoding.ASCII.GetBytes("123456789");

        ushort partial = Crc16.Compute(data.AsSpan(0, 4));
        ushort full = Crc16.Update(partial, data.AsSpan(4));

        Assert.Equal(Crc16.Compute(data), full);
    }
}
