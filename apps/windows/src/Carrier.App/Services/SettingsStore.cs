using System.Text.Json;
using System.Text.Json.Serialization;

namespace Carrier.App.Services;

public enum AppearanceMode
{
    System,
    Light,
    Dark,
}

public enum VisualTheme
{
    Fluent,
    Radio,
    Mesh,
}

/// <remarks>
/// Properties whose default is not the type's default use <c>set</c>, not <c>init</c>: the JSON
/// source generator assigns every <c>init</c> property, so one missing from an older file would
/// get <c>false</c> instead of its initializer. Change settings through <c>with</c>.
/// </remarks>
public sealed record AppSettings
{
    public VisualTheme Theme { get; init; } = VisualTheme.Fluent;

    public AppearanceMode Mode { get; init; } = AppearanceMode.System;

    /// <summary>Serial port of the last successful connection, reconnected at startup.</summary>
    public string? LastPort { get; init; }

    /// <summary>Bluetooth address of the last device connected over BLE, reconnected at startup.</summary>
    public ulong? LastBleAddress { get; init; }

    public string? LastBleName { get; init; }

    /// <summary>Download new versions in the background and install them on the next start.</summary>
    public bool AutoUpdate { get; set; } = true;

    /// <summary>Show Windows notifications for new messages, failed deliveries and device alerts.</summary>
    public bool Notifications { get; set; } = true;

    /// <summary>Closing the window keeps Carrier running in the notification area, still receiving.</summary>
    public bool CloseToTray { get; set; } = true;
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class AppSettingsJsonContext : JsonSerializerContext;

/// <summary>
/// Persists user preferences as JSON in the profile folder (<see cref="AppPaths"/>)
/// (the app runs unpackaged, so ApplicationData is not available).
/// </summary>
public sealed class SettingsStore
{
    private readonly string _path;

    public SettingsStore()
        : this(AppPaths.File("settings.json"))
    {
    }

    public SettingsStore(string path)
    {
        _path = path;
        Current = Load();
    }

    public AppSettings Current { get; private set; }

    public void Update(Func<AppSettings, AppSettings> change)
    {
        Current = change(Current);
        Save();
    }

    private AppSettings Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                using FileStream stream = File.OpenRead(_path);
                return JsonSerializer.Deserialize(stream, AppSettingsJsonContext.Default.AppSettings) ?? new AppSettings();
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Corrupted or unreadable settings fall back to defaults.
        }

        return new AppSettings();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            string json = JsonSerializer.Serialize(Current, AppSettingsJsonContext.Default.AppSettings);
            File.WriteAllText(_path, json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Preferences are best effort; the app keeps working with in-memory values.
        }
    }
}
