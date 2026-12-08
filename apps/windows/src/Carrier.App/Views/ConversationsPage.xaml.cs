using Carrier.App.ViewModels;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Carrier.App.Views;

public sealed partial class ConversationsPage : Page
{
    public ConversationsPage()
    {
        InitializeComponent();
    }

    // Kept on the App level so the conversation state survives navigation.
    public ConversationsViewModel ViewModel { get; } = App.Conversations;

    private void OnDraftKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter)
        {
            return;
        }

        e.Handled = true;
        if (ViewModel.SendCommand.CanExecute(null))
        {
            ViewModel.SendCommand.Execute(null);
        }
    }
}
