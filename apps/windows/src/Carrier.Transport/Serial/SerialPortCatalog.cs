using System.IO.Ports;
using System.Management;
using System.Text.RegularExpressions;

namespace Carrier.Transport.Serial;

/// <summary>A COM port with the driver's friendly name, e.g. "USB-SERIAL CH340 (COM3)".</summary>
public sealed record SerialPortInfo(string PortName, string Description)
{
    public string DisplayName => string.IsNullOrWhiteSpace(Description) || Description.Contains(PortName, StringComparison.OrdinalIgnoreCase)
        ? (string.IsNullOrWhiteSpace(Description) ? PortName : Description)
        : $"{Description} ({PortName})";

    /// <summary>
    /// True for USB-serial chips commonly found on ESP boards (CH340, CP210x, FTDI, native USB CDC).
    /// Used only to sort likely devices first.
    /// </summary>
    public bool LooksLikeDevBoard =>
        Description.Contains("CH340", StringComparison.OrdinalIgnoreCase)
        || Description.Contains("CH910", StringComparison.OrdinalIgnoreCase)
        || Description.Contains("CP210", StringComparison.OrdinalIgnoreCase)
        || Description.Contains("FTDI", StringComparison.OrdinalIgnoreCase)
        || Description.Contains("USB Serial", StringComparison.OrdinalIgnoreCase)
        || Description.Contains("USB-SERIAL", StringComparison.OrdinalIgnoreCase)
        || Description.Contains("USB JTAG", StringComparison.OrdinalIgnoreCase);
}

public static partial class SerialPortCatalog
{
    /// <summary>Lists the serial ports present now, likely development boards first.</summary>
    public static IReadOnlyList<SerialPortInfo> GetPorts()
    {
        Dictionary<string, string> descriptions = QueryFriendlyNames();

        return SerialPort.GetPortNames()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(name => new SerialPortInfo(name, descriptions.GetValueOrDefault(name, string.Empty)))
            .OrderByDescending(p => p.LooksLikeDevBoard)
            .ThenBy(p => PortNumber(p.PortName))
            .ToList();
    }

    private static Dictionary<string, string> QueryFriendlyNames()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_PnPEntity WHERE Name LIKE '%(COM%'");
            foreach (ManagementBaseObject device in searcher.Get())
            {
                using (device)
                {
                    if (device["Name"] is string name && ComPortPattern().Match(name) is { Success: true } match)
                    {
                        string port = match.Groups["port"].Value;
                        result[port] = name[..match.Index].Trim();
                    }
                }
            }
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            // Friendly names are optional; fall back to bare port names.
        }

        return result;
    }

    private static int PortNumber(string portName) =>
        int.TryParse(portName.AsSpan(3), out int number) ? number : int.MaxValue;

    [GeneratedRegex(@"\((?<port>COM\d+)\)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex ComPortPattern();
}
