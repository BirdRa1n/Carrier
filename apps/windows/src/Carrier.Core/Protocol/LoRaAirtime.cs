namespace Carrier.Core.Protocol;

/// <summary>Time on air of a LoRa packet (Semtech SX127x datasheet formula, explicit header, CRC on).</summary>
public static class LoRaAirtime
{
    public static TimeSpan Estimate(RadioConfig radio, int payloadLength)
    {
        ArgumentNullException.ThrowIfNull(radio);
        ArgumentOutOfRangeException.ThrowIfNegative(payloadLength);

        int sf = radio.SpreadingFactor;
        double symbol = Math.Pow(2, sf) / radio.BandwidthHz;
        int lowDataRateOptimize = symbol > 0.016 ? 1 : 0;
        int codingRate = Math.Clamp(radio.CodingRate - 4, 1, 4);

        double preamble = (radio.Preamble + 4.25) * symbol;
        double numerator = (8 * payloadLength) - (4 * sf) + 28 + 16;
        double symbols = 8 + Math.Max(Math.Ceiling(numerator / (4 * (sf - (2 * lowDataRateOptimize)))) * (codingRate + 4), 0);

        return TimeSpan.FromSeconds(preamble + (symbols * symbol));
    }
}
