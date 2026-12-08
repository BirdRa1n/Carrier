using Carrier.App.ViewModels;
using Microsoft.UI.Xaml.Controls;

namespace Carrier.App.Views;

public sealed partial class SettingsPage : Page
{
    public SettingsPage()
    {
        InitializeComponent();
    }

    public SettingsViewModel ViewModel { get; } = new(App.Theme);
}
