namespace Carrier.App.Services;

/// <summary>
/// Where the app keeps its files: %LOCALAPPDATA%\Carrier, or %LOCALAPPDATA%\Carrier\profiles\&lt;name&gt;
/// when started with <c>--profile &lt;name&gt;</c>. Profiles let two instances (two identities,
/// two devices) run side by side on one PC, which is how the radio link is tested.
/// </summary>
public static class AppPaths
{
    static AppPaths()
    {
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Carrier");
        Profile = ReadProfile(Environment.GetCommandLineArgs());
        DataDirectory = Profile is null ? root : Path.Combine(root, "profiles", Profile);
    }

    /// <summary>Profile name from the command line, or <c>null</c> for the default profile.</summary>
    public static string? Profile { get; }

    public static string DataDirectory { get; }

    public static string File(string name) => Path.Combine(DataDirectory, name);

    /// <summary>Folder with the images sent and received, created on first use.</summary>
    public static string MediaDirectory => Directory.CreateDirectory(Path.Combine(DataDirectory, "media")).FullName;

    private static string? ReadProfile(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--profile", StringComparison.OrdinalIgnoreCase))
            {
                string name = args[i + 1].Trim();
                bool valid = name.Length is > 0 and <= 32 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
                return valid ? name : null;
            }
        }

        return null;
    }
}
