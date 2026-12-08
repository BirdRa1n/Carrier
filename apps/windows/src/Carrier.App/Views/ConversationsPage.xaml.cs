using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Carrier.App.Services;
using Carrier.App.ViewModels;
using Carrier.Core.Messaging;
using Carrier.Core.Protocol;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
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

    private async void OnAttachClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedConversation is not { } conversation || !App.Messaging.HasIdentity)
        {
            return;
        }

        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary, ViewMode = PickerViewMode.Thumbnail };
        foreach (string type in (string[])[".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".webp", ".heic"])
        {
            picker.FileTypeFilter.Add(type);
        }

        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));
        if (await picker.PickSingleFileAsync() is not { } file)
        {
            return;
        }

        PreparedImage image;
        try
        {
            using IRandomAccessStream stream = await file.OpenReadAsync();
            image = await ImageCompressor.PrepareAsync(stream);
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            await ShowMessageAsync("Não foi possível abrir a foto", $"O arquivo {file.Name} não é uma imagem que o Windows consiga ler.");
            return;
        }

        int plaintext = 1 + ImageContent.HeaderLength + image.Jpeg.Length;
        int packets = PacketBudget.PacketsFor(plaintext);
        if (packets > PacketBudget.MaxFragments)
        {
            await ShowMessageAsync("Foto grande demais", "Mesmo reduzida, a foto não cabe numa mensagem.");
            return;
        }

        if (await ConfirmImageAsync(conversation.Name, image, packets, plaintext))
        {
            App.Messaging.SendImage(conversation.AddressValue, image);
        }
    }

    private async Task<bool> ConfirmImageAsync(string name, PreparedImage image, int packets, int plaintext)
    {
        var preview = new BitmapImage();
        using (var stream = new InMemoryRandomAccessStream())
        {
            await stream.WriteAsync(image.Jpeg.AsBuffer());
            stream.Seek(0);
            await preview.SetSourceAsync(stream);
        }

        RadioConfig radio = App.Device.Radio ?? RadioConfig.Default;
        TimeSpan airtime = TimeSpan.Zero;
        for (int i = 0; i < packets; i++)
        {
            int chunk = packets == 1
                ? plaintext
                : Math.Min(PacketBudget.FragmentPayload, plaintext - (i * PacketBudget.FragmentPayload));
            int onAir = PacketBudget.HeaderLength + (packets == 1 ? 0 : PacketBudget.FragmentFieldsLength) + chunk + PacketBudget.AuthTagLength;
            airtime += LoRaAirtime.Estimate(radio, onAir);
        }

        var culture = CultureInfo.GetCultureInfo("pt-BR");
        var content = new StackPanel { Spacing = 12 };
        var picture = new Image
        {
            Source = preview,
            Width = Math.Min(image.Width * 2, 288),
            HorizontalAlignment = HorizontalAlignment.Left,
            Stretch = Stretch.Uniform,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(picture, "Prévia da foto reduzida");
        content.Children.Add(picture);
        content.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = string.Create(culture,
                $"{image.Width} × {image.Height} pixels · {ConversationsViewModel.FormatSize(image.Jpeg.Length)} · {packets} pacotes · cerca de {airtime.TotalSeconds:0} s de rádio."),
        });
        content.Children.Add(new TextBlock
        {
            Style = (Style)Application.Current.Resources["CarrierMetaTextStyle"],
            TextWrapping = TextWrapping.Wrap,
            Text = "A foto vai sem metadados (local, data, câmera). Enquanto ela é enviada, o rádio fica ocupado.",
        });

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"Enviar foto para {name}?",
            Content = content,
            PrimaryButtonText = "Enviar",
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Primary,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private async Task ShowMessageAsync(string title, string message)
    {
        var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = title, Content = message, CloseButtonText = "Fechar" };
        await dialog.ShowAsync();
    }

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
