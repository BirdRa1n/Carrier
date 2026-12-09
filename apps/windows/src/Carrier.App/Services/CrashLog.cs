using System.Globalization;

namespace Carrier.App.Services;

/// <summary>
/// Appends an unhandled exception to <c>crash.log</c> in the profile folder, so a crash leaves
/// its cause behind. It records only the exception (type, message, stack), never app data.
/// </summary>
internal static class CrashLog
{
    private const long MaxBytes = 256 * 1024;

    public static void Write(Exception? exception)
    {
        if (exception is null)
        {
            return;
        }

        try
        {
            string path = AppPaths.File("crash.log");
            if (File.Exists(path) && new FileInfo(path).Length > MaxBytes)
            {
                File.Delete(path);
            }

            string time = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);
            File.AppendAllText(path, $"[{time}] {exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Crashing anyway: nothing more to do.
        }
    }
}
