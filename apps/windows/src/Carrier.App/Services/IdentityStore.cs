using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Carrier.Core.Crypto;

namespace Carrier.App.Services;

internal sealed record StoredIdentity(int Version, string Protected);

[JsonSerializable(typeof(StoredIdentity))]
internal sealed partial class IdentityJsonContext : JsonSerializerContext;

/// <summary>
/// Keeps the private keys in identity.json, encrypted with DPAPI for the current Windows user
/// (docs/SECURITY.md). Only this user on this PC can read them back.
/// </summary>
public sealed class IdentityStore
{
    private static readonly byte[] Entropy = Encoding.ASCII.GetBytes("carrier/v0/identity");

    private readonly string _path;

    public IdentityStore(string path)
    {
        _path = path;
    }

    public CarrierIdentity? Load()
    {
        if (!File.Exists(_path))
        {
            return null;
        }

        StoredIdentity? stored = JsonSerializer.Deserialize(File.ReadAllText(_path), IdentityJsonContext.Default.StoredIdentity);
        if (stored is not { Version: 1 })
        {
            throw new InvalidDataException("identity.json has an unknown format.");
        }

        byte[] keys = ProtectedData.Unprotect(Convert.FromBase64String(stored.Protected), Entropy, DataProtectionScope.CurrentUser);
        try
        {
            return CarrierIdentity.FromPrivateKeys(keys.AsSpan(0, 32), keys.AsSpan(32, 32));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(keys);
        }
    }

    public void Save(CarrierIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);

        (byte[] seed, byte[] agreement) = identity.ExportPrivateKeys();
        byte[] keys = [.. seed, .. agreement];
        try
        {
            byte[] protectedKeys = ProtectedData.Protect(keys, Entropy, DataProtectionScope.CurrentUser);
            var stored = new StoredIdentity(1, Convert.ToBase64String(protectedKeys));

            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(stored, IdentityJsonContext.Default.StoredIdentity));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(seed);
            CryptographicOperations.ZeroMemory(agreement);
            CryptographicOperations.ZeroMemory(keys);
        }
    }
}

/// <summary>Writes through a temporary file so a crash never leaves a half-written file.</summary>
internal static class AtomicFile
{
    public static void WriteAllText(string path, string contents)
    {
        string temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
        {
            writer.Write(contents);
            writer.Flush();
            stream.Flush(flushToDisk: true);
        }

        File.Move(temp, path, overwrite: true);
    }
}
