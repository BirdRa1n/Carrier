using Carrier.App.Services;
using Carrier.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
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

    private async void OnVerifyClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedConversation is not { } conversation
            || App.Messaging.FindContact(conversation.AddressValue) is not { } contact
            || !App.Messaging.HasIdentity)
        {
            return;
        }

        string[] groups = contact.SafetyNumber.Split(' ');
        var number = new TextBlock
        {
            FontFamily = new FontFamily("Consolas"),
            FontSize = 20,
            LineHeight = 30,
            IsTextSelectionEnabled = true,
            Text = string.Join(' ', groups.Take(4)) + "\n" + string.Join(' ', groups.Skip(4)),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(number, "Número de segurança");

        var content = new StackPanel { Spacing = 16, MaxWidth = 420 };
        content.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = $"Compare este número com o que aparece no aparelho de {contact.Name}, pessoalmente ou por um canal de confiança. "
                + "Se for igual nos dois, ninguém trocou as chaves no caminho.",
        });
        content.Children.Add(number);
        content.Children.Add(new TextBlock
        {
            Style = (Style)Application.Current.Resources["CarrierMetaTextStyle"],
            TextWrapping = TextWrapping.Wrap,
            Text = contact.Verified
                ? "Você já marcou este contato como verificado."
                : "Se os números forem diferentes, não marque: peça o código de novo, pessoalmente.",
        });

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"Verificar {contact.Name}",
            Content = content,
            PrimaryButtonText = contact.Verified ? "Remover verificação" : "Os números são iguais",
            CloseButtonText = "Fechar",
            DefaultButton = ContentDialogButton.Close,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            App.Messaging.SetVerified(contact.Address, !contact.Verified);
        }
    }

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
