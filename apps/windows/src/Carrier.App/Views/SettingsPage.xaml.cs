using Carrier.App.Services;
using Carrier.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace Carrier.App.Views;

public sealed partial class SettingsPage : Page
{
    public SettingsPage()
    {
        InitializeComponent();
    }

    public SettingsViewModel ViewModel { get; } = new(App.Theme, App.Device);

    public MessagingService Messaging { get; } = App.Messaging;

    public UpdateService Updates { get; } = App.Updates;

    private async void OnCheckUpdatesClick(object sender, RoutedEventArgs e) => await Updates.CheckAsync();

    private void OnRestartToUpdateClick(object sender, RoutedEventArgs e) => Updates.RestartToUpdate();

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        ViewModel.Detach();
        base.OnNavigatedFrom(e);
    }

    private void OnCreateIdentityClick(object sender, RoutedEventArgs e) => Messaging.CreateIdentity();

    private async void OnOfferLinkClick(object sender, RoutedEventArgs e) => await LinkDialogs.ShowOfferAsync(XamlRoot, Messaging);

    private async void OnJoinLinkClick(object sender, RoutedEventArgs e) => await LinkDialogs.ShowJoinAsync(XamlRoot, Messaging);

    private async void OnRelayToggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch toggle && toggle.IsEnabled)
        {
            await ViewModel.Device.SetRelayAsync(toggle.IsOn);
        }
    }
}
