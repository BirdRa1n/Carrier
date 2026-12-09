namespace Carrier.App.Services;

/// <summary>
/// Keeps one Carrier per profile (<see cref="AppPaths.Profile"/>). A second launch signals the
/// running one, which shows its window (it may be hidden in the notification area), and exits.
/// </summary>
public static class SingleInstance
{
    private static readonly string Key = $"Carrier-{AppPaths.Profile ?? "default"}-{Environment.UserName}";
    private static Mutex? _mutex;
    private static EventWaitHandle? _show;

    /// <summary>Raised on a background thread when another launch asks for the window.</summary>
    public static event EventHandler? ShowRequested;

    /// <summary>
    /// <c>true</c> when this is the first instance; otherwise wakes the running one and returns <c>false</c>.
    /// </summary>
    public static bool TryClaim()
    {
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{Key}-show");
        _mutex = new Mutex(initiallyOwned: true, $@"Local\{Key}", out bool created);
        if (!created)
        {
            _show.Set();
            return false;
        }

        var listener = new Thread(Listen) { IsBackground = true, Name = "Carrier single instance" };
        listener.Start();
        return true;
    }

    private static void Listen()
    {
        while (_show!.WaitOne())
        {
            ShowRequested?.Invoke(null, EventArgs.Empty);
        }
    }
}
