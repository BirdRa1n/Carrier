using System.Collections.Specialized;
using System.ComponentModel;
using Carrier.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Windows.ApplicationModel.DataTransfer;

namespace Carrier.App.Views;

public sealed partial class ContactsPage : Page, INotifyPropertyChanged
{
    public ContactsPage()
    {
        InitializeComponent();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public MessagingService Messaging { get; } = App.Messaging;

    public bool HasContacts => Messaging.Contacts.Count > 0;

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        Messaging.Contacts.CollectionChanged += OnContactsChanged;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        Messaging.Contacts.CollectionChanged -= OnContactsChanged;
        base.OnNavigatedFrom(e);
    }

    private void OnContactsChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasContacts)));

    private void OnCreateIdentityClick(object sender, RoutedEventArgs e) => Messaging.CreateIdentity();

    private void OnCopyCodeClick(object sender, RoutedEventArgs e)
    {
        var package = new DataPackage();
        package.SetText(Messaging.ContactCode);
        Clipboard.SetContent(package);
        CopyLabel.Text = "Copiado";
    }

    private void OnAddContactClick(object sender, RoutedEventArgs e)
    {
        string name = NameBox.Text;
        string? error = Messaging.AddContact(name, CodeBox.Text);

        AddResult.Visibility = Visibility.Visible;
        if (error is null)
        {
            AddResult.Text = $"Contato adicionado: {name.Trim()}. A conversa já está em Conversas.";
            NameBox.Text = string.Empty;
            CodeBox.Text = string.Empty;
        }
        else
        {
            AddResult.Text = error;
        }
    }
}
