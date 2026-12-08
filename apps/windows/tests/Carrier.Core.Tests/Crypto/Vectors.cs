using System.Text.Json;
using Carrier.Core.Crypto;

namespace Carrier.Core.Tests.Crypto;

/// <summary>Loads protocol/test-vectors/*.json, copied next to the test assembly.</summary>
internal static class Vectors
{
    public static IEnumerable<JsonElement> Cases(string file)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "vectors", file);
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.GetProperty("cases").EnumerateArray().Select(c => c.Clone()).ToList();
    }

    public static JsonElement Case(string file, string name) => Cases(file).Single(c => c.GetProperty("name").GetString() == name);

    public static byte[] Hex(this JsonElement element, string property) => Convert.FromHexString(element.GetProperty(property).GetString()!);

    public static string Text(this JsonElement element, string property) => element.GetProperty(property).GetString()!;

    /// <summary>The fixed identities "alice" and "bob" of identity.json.</summary>
    public static CarrierIdentity Person(string name)
    {
        JsonElement input = Case("identity.json", name).GetProperty("input");
        return CarrierIdentity.FromPrivateKeys(input.Hex("ed25519_seed"), input.Hex("x25519_private"));
    }
}
