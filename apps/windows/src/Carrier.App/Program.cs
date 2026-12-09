using Microsoft.UI.Dispatching;
using Carrier.App.Services;
using Microsoft.UI.Xaml;
using Velopack;

namespace Carrier.App;

/// <summary>
/// Entry point. Replaces the XAML-generated Main (DISABLE_XAML_GENERATED_MAIN) so Velopack runs
/// first: it handles the install, update and uninstall hooks, and applies an update downloaded in
/// a previous session before the window opens.
/// </summary>
public static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        VelopackApp.Build().Run();

        WinRT.ComWrappersSupport.InitializeComWrappers();

        // One instance per profile: it owns the serial port and keeps running in the tray, so a
        // second launch just brings its window back.
        if (!SingleInstance.TryClaim())
        {
            return;
        }

        Application.Start(callback =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
    }
}
