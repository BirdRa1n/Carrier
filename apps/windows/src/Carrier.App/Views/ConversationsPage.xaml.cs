using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Carrier.App.Services;
using Carrier.App.ViewModels;
using Carrier.Core.Messaging;
using Carrier.Core.Protocol;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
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
        byte[] original;
        try
        {
            using IRandomAccessStream stream = await file.OpenReadAsync();
            image = await ImageCompressor.PrepareAsync(stream);
            original = await ReadAllAsync(file);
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

        await SendPhotoAsync(conversation.Name, conversation.AddressValue, image, original, packets, plaintext);
    }

    private static async Task<byte[]> ReadAllAsync(StorageFile file)
    {
        IBuffer buffer = await FileIO.ReadBufferAsync(file);
        return buffer.ToArray();
    }

    /// <summary>
    /// Asks which quality to send (docs/DECISIONS.md D-014, D-015), showing size, packets and
    /// airtime of each, then encodes and sends the chosen one.
    /// </summary>
    private async Task SendPhotoAsync(string name, uint address, PreparedImage image, byte[] original, int packets, int plaintext)
    {
        var preview = new BitmapImage();
        using (var stream = new InMemoryRandomAccessStream())
        {
            await stream.WriteAsync(image.Jpeg.AsBuffer());
            stream.Seek(0);
            await preview.SetSourceAsync(stream);
        }

        RadioConfig radio = App.Device.Radio ?? RadioConfig.Default;
        TimeSpan guaranteedAirtime = TimeSpan.Zero;
        for (int i = 0; i < packets; i++)
        {
            int chunk = packets == 1
                ? plaintext
                : Math.Min(PacketBudget.FragmentPayload, plaintext - (i * PacketBudget.FragmentPayload));
            int onAir = PacketBudget.HeaderLength + (packets == 1 ? 0 : PacketBudget.FragmentFieldsLength) + chunk + PacketBudget.AuthTagLength;
            guaranteedAirtime += LoRaAirtime.Estimate(radio, onAir);
        }

        TimeSpan fullPacket = LoRaAirtime.Estimate(radio, PacketBudget.MaxPacketLength);
        bool hdAllowed = radio.SpreadingFactor < 12;
        var culture = CultureInfo.GetCultureInfo("pt-BR");

        string Option(PhotoQuality quality)
        {
            (int side, int bytes) = PhotoEncoder.Budget(quality);
            int count = PhotoEncoder.EstimatePackets(quality);
            return string.Create(culture,
                $"{(quality == PhotoQuality.Hd ? "HD 720p" : "Full HD")} · prévia + {side} px · até {ConversationsViewModel.FormatSize(bytes + PhotoEncoder.PreviewBytes)} · {count} pacotes · {Duration(fullPacket * count)} de rádio");
        }

        var choices = new RadioButtons { Header = "Qualidade" };
        choices.Items.Add(new RadioButton
        {
            Content = string.Create(culture,
                $"Garantida · {image.Width} × {image.Height} · {ConversationsViewModel.FormatSize(image.Jpeg.Length)} · {packets} pacotes · {Duration(guaranteedAirtime)} de rádio"),
        });
        choices.Items.Add(new RadioButton { Content = Option(PhotoQuality.Hd), IsEnabled = hdAllowed });
        choices.Items.Add(new RadioButton { Content = Option(PhotoQuality.FullHd), IsEnabled = hdAllowed });
        choices.SelectedIndex = 0;

        var content = new StackPanel { Spacing = 12, MaxWidth = 520 };
        var picture = new Image
        {
            Source = preview,
            Width = Math.Min(image.Width * 2, 288),
            HorizontalAlignment = HorizontalAlignment.Left,
            Stretch = Stretch.Uniform,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(picture, "Prévia da foto reduzida");
        content.Children.Add(picture);
        content.Children.Add(choices);
        content.Children.Add(new TextBlock
        {
            Style = (Style)Application.Current.Resources["CarrierMetaTextStyle"],
            TextWrapping = TextWrapping.Wrap,
            Text = (hdAllowed
                    ? "Em HD, uma prévia chega primeiro e a foto melhora quando o resto chegar. Se pedaços se perderem, só a quantidade que falta é pedida de novo no fim. "
                    : "Em SF12 o rádio é lento demais para HD; mude o fator de espalhamento nas configurações para liberar. ")
                + "A foto vai sem metadados (local, data, câmera). Enquanto ela é enviada, o rádio fica ocupado.",
        });
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        content.Children.Add(status);

        IReadOnlyList<PhotoLayer>? layers = null;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"Enviar foto para {name}?",
            Content = content,
            PrimaryButtonText = "Enviar",
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            if (choices.SelectedIndex == 0)
            {
                return;
            }

            // Encoding a large photo takes a few seconds; keep the dialog open meanwhile.
            ContentDialogButtonClickDeferral deferral = args.GetDeferral();
            PhotoQuality quality = choices.SelectedIndex == 1 ? PhotoQuality.Hd : PhotoQuality.FullHd;
            choices.IsEnabled = false;
            dialog.IsPrimaryButtonEnabled = false;
            status.Text = "Preparando a foto em HD…";
            status.Visibility = Visibility.Visible;
            try
            {
                layers = await Task.Run(() => PhotoEncoder.Encode(original, quality));
            }
            catch (ImageMagick.MagickException)
            {
                status.Text = "Não foi possível converter esta foto para HD. Tente a qualidade garantida.";
                choices.IsEnabled = true;
                dialog.IsPrimaryButtonEnabled = true;
                args.Cancel = true;
            }
            finally
            {
                deferral.Complete();
            }
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        if (layers is null)
        {
            App.Messaging.SendImage(address, image);
        }
        else
        {
            App.Messaging.SendPhoto(address, layers);
        }
    }

    private static string Duration(TimeSpan time) => time.TotalSeconds < 90
        ? $"cerca de {time.TotalSeconds:0} s"
        : string.Create(CultureInfo.GetCultureInfo("pt-BR"), $"cerca de {time.TotalMinutes:0.0} min");

    private async void OnMicClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.StartRecording() is { } error)
        {
            await ShowMessageAsync("Não foi possível gravar", error);
        }
    }

    private void OnVoicePlayClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ViewModels.MessageViewModel message)
        {
            ViewModel.TogglePlayback(message);
        }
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

    // ---- Photo viewer ------------------------------------------------------------------------

    private List<MessageViewModel> _viewerPhotos = [];
    private int _viewerIndex;
    private bool _viewerFitPending;

    private void OnPhotoClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is MessageViewModel message)
        {
            OpenViewer(message);
        }
    }

    private void OpenViewer(MessageViewModel message)
    {
        if (ViewModel.SelectedConversation is not { } conversation || message.ImagePath is null)
        {
            return;
        }

        _viewerPhotos = conversation.Messages
            .Where(m => m.Kind == MessageKind.Image && m.ImagePath is { } p && File.Exists(p))
            .ToList();
        _viewerIndex = Math.Max(0, _viewerPhotos.IndexOf(message));
        if (_viewerPhotos.Count == 0)
        {
            return;
        }

        PhotoViewer.Visibility = Visibility.Visible;
        ShowViewerPhoto();
        ViewerClose.Focus(FocusState.Programmatic);
    }

    private void ShowViewerPhoto()
    {
        MessageViewModel photo = _viewerPhotos[_viewerIndex];
        string who = photo.IsOutgoing ? "Você" : ViewModel.SelectedConversation?.Name ?? string.Empty;
        ViewerTitle.Text = _viewerPhotos.Count > 1 ? $"{who} · {_viewerIndex + 1} de {_viewerPhotos.Count}" : who;
        ViewerDetails.Text = photo.PhotoDetails;

        // Full resolution here, unlike the bubble, which decodes at its own small size.
        ViewerImage.Source = new BitmapImage(new Uri(photo.ImagePath!));
        ViewerImage.Width = photo.PixelWidth;
        ViewerImage.Height = photo.PixelHeight;
        AutomationProperties.SetName(ViewerImage, photo.ImageDescription);

        ViewerPrevious.Visibility = _viewerIndex > 0 ? Visibility.Visible : Visibility.Collapsed;
        ViewerNext.Visibility = _viewerIndex < _viewerPhotos.Count - 1 ? Visibility.Visible : Visibility.Collapsed;

        _viewerFitPending = true;
        ViewerScroll.UpdateLayout();
        FitViewerPhoto();
    }

    /// <summary>Zoom that fits the whole photo, never above 100 % so small photos stay sharp.</summary>
    private float FitZoom()
    {
        MessageViewModel photo = _viewerPhotos[_viewerIndex];
        double width = ViewerScroll.ViewportWidth - 32;
        double height = ViewerScroll.ViewportHeight - 32;
        if (width <= 0 || height <= 0 || photo.PixelWidth <= 0 || photo.PixelHeight <= 0)
        {
            return 1;
        }

        return (float)Math.Min(1, Math.Min(width / photo.PixelWidth, height / photo.PixelHeight));
    }

    private void FitViewerPhoto()
    {
        if (ViewerScroll.ViewportWidth <= 0)
        {
            return; // Not laid out yet; OnViewerViewChanged or SizeChanged retries.
        }

        _viewerFitPending = false;
        ViewerScroll.ChangeView(0, 0, FitZoom(), disableAnimation: true);
        UpdateZoomText(FitZoom());
    }

    private void ZoomViewer(float factor)
    {
        float zoom = Math.Clamp(factor, ViewerScroll.MinZoomFactor, ViewerScroll.MaxZoomFactor);
        double centerX = (ViewerScroll.HorizontalOffset + ViewerScroll.ViewportWidth / 2) / ViewerScroll.ZoomFactor;
        double centerY = (ViewerScroll.VerticalOffset + ViewerScroll.ViewportHeight / 2) / ViewerScroll.ZoomFactor;
        ViewerScroll.ChangeView(
            centerX * zoom - ViewerScroll.ViewportWidth / 2,
            centerY * zoom - ViewerScroll.ViewportHeight / 2,
            zoom);
    }

    private void UpdateZoomText(float zoom) =>
        ViewerZoom.Text = $"{Math.Round(zoom * 100).ToString(CultureInfo.InvariantCulture)} %";

    private void OnViewerViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_viewerFitPending)
        {
            FitViewerPhoto();
            return;
        }

        UpdateZoomText(ViewerScroll.ZoomFactor);
    }

    private void OnViewerDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        // Toggle between fitting the window and 100 % around the point that was double-clicked.
        float fit = FitZoom();
        if (Math.Abs(ViewerScroll.ZoomFactor - fit) > 0.01f)
        {
            ViewerScroll.ChangeView(0, 0, fit);
            return;
        }

        Windows.Foundation.Point point = e.GetPosition(ViewerImage);
        ViewerScroll.ChangeView(
            point.X - ViewerScroll.ViewportWidth / 2,
            point.Y - ViewerScroll.ViewportHeight / 2,
            1);
    }

    private void OnZoomInClick(object sender, RoutedEventArgs e) => ZoomViewer(ViewerScroll.ZoomFactor * 1.25f);

    private void OnZoomOutClick(object sender, RoutedEventArgs e) => ZoomViewer(ViewerScroll.ZoomFactor / 1.25f);

    private void OnPreviousPhotoClick(object sender, RoutedEventArgs e) => StepViewer(-1);

    private void OnNextPhotoClick(object sender, RoutedEventArgs e) => StepViewer(1);

    private void StepViewer(int delta)
    {
        int next = _viewerIndex + delta;
        if (next >= 0 && next < _viewerPhotos.Count)
        {
            _viewerIndex = next;
            ShowViewerPhoto();
        }
    }

    private void OnCloseViewerClick(object sender, RoutedEventArgs e) => CloseViewer();

    private void CloseViewer()
    {
        PhotoViewer.Visibility = Visibility.Collapsed;
        ViewerImage.Source = null;
        _viewerPhotos = [];
        DraftBox.Focus(FocusState.Programmatic);
    }

    private void OnViewerKeyDown(object sender, KeyRoutedEventArgs e)
    {
        bool control = Microsoft.UI.Input.InputKeyboardSource
            .GetKeyStateForCurrentThread(VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        switch (e.Key)
        {
            case VirtualKey.Escape:
                CloseViewer();
                break;
            case VirtualKey.Left:
                StepViewer(-1);
                break;
            case VirtualKey.Right:
                StepViewer(1);
                break;
            case (VirtualKey)187 or VirtualKey.Add when control: // Ctrl + "+" / "="
                ZoomViewer(ViewerScroll.ZoomFactor * 1.25f);
                break;
            case (VirtualKey)189 or VirtualKey.Subtract when control:
                ZoomViewer(ViewerScroll.ZoomFactor / 1.25f);
                break;
            case VirtualKey.Number0 when control:
                FitViewerPhoto();
                break;
            case VirtualKey.S when control:
                OnSavePhotoClick(sender, e);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private async void OnSavePhotoClick(object sender, RoutedEventArgs e)
    {
        if (_viewerPhotos.Count == 0 || _viewerPhotos[_viewerIndex].ImagePath is not { } path)
        {
            return;
        }

        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.PicturesLibrary,
            SuggestedFileName = $"Carrier {DateTime.Now:yyyy-MM-dd HH-mm-ss}",
        };
        picker.FileTypeChoices.Add("Imagem JPEG", [Path.GetExtension(path) is { Length: > 0 } ext ? ext : ".jpg"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));

        if (await picker.PickSaveFileAsync() is { } file)
        {
            await FileIO.WriteBytesAsync(file, await File.ReadAllBytesAsync(path));
        }
    }

    private void OnViewerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (PhotoViewer.Visibility == Visibility.Visible && _viewerPhotos.Count > 0
            && Math.Abs(ViewerScroll.ZoomFactor - FitZoom()) > 0.01f && ViewerScroll.ZoomFactor < FitZoom())
        {
            FitViewerPhoto();
        }
    }
}
