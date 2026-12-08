using Carrier.App.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace Carrier.App.Views;

public sealed partial class NetworkPage : Page
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(10);

    private readonly DispatcherQueueTimer _timer;

    public NetworkPage()
    {
        InitializeComponent();

        _timer = DispatcherQueue.CreateTimer();
        _timer.Interval = RefreshInterval;
        _timer.Tick += async (_, _) => await Device.RefreshNetworkAsync();
    }

    public DeviceService Device { get; } = App.Device;

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _timer.Start();
        await Device.RefreshNetworkAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _timer.Stop();
        base.OnNavigatedFrom(e);
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e) => await Device.RefreshNetworkAsync();
}
