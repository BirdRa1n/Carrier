using Microsoft.UI.Dispatching;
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
        Application.Start(callback =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
    }
}
