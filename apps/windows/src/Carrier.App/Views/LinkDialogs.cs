using System.Globalization;
using System.Net.Sockets;
using Carrier.App.Services;
using Carrier.Core.Linking;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Carrier.App.Views;

/// <summary>The two dialogs of device linking (PROTOCOL.md §7, D-029).</summary>
internal static class LinkDialogs
{
    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(5);

    /// <summary>On a device with an identity: shows a one-time code and waits for the new device.</summary>
    public static async Task ShowOfferAsync(XamlRoot root, MessagingService messaging)
    {
        LinkSecret secret = LinkSecret.Create();
        using var cancel = new CancellationTokenSource(CodeLifetime);
        DateTimeOffset expires = DateTimeOffset.Now + CodeLifetime;

        var code = new TextBlock
        {
            Text = secret.GroupedCode,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 24,
            IsTextSelectionEnabled = true,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        var ring = new ProgressRing { IsActive = true, Width = 20, Height = 20 };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var warning = new TextBlock
        {
            Text = "Quem tiver este código recebe sua identidade e suas conversas. Não o mostre a mais ninguém.",
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            TextWrapping = TextWrapping.Wrap,
        };
        var content = new StackPanel
        {
            Spacing = 12,
            MaxWidth = 440,
            Children =
            {
                Paragraph("No outro dispositivo, abra Configurações → Conta e segurança, escolha “Usar código de vínculo” e digite este código. Os dois precisam estar na mesma rede Wi-Fi: o roteador de casa ou o hotspot do celular, sem precisar de internet."),
                code,
                StatusRow(ring, status),
                warning,
            },
        };

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = "Vincular novo dispositivo",
            Content = content,
            CloseButtonText = "Cancelar",
        };

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        void UpdateCountdown()
        {
            TimeSpan left = expires - DateTimeOffset.Now;
            status.Text = left > TimeSpan.Zero
                ? $"Aguardando o outro dispositivo… O código vale por mais {left:m\\:ss}."
                : "O código expirou.";
        }

        timer.Tick += (_, _) => UpdateCountdown();
        UpdateCountdown();
        timer.Start();

        void Finish(string message)
        {
            timer.Stop();
            ring.IsActive = false;
            ring.Visibility = Visibility.Collapsed;
            code.Visibility = Visibility.Collapsed;
            warning.Visibility = Visibility.Collapsed;
            status.Text = message;
            dialog.CloseButtonText = "Fechar";
        }

        Task offer = RunOfferAsync();
        await dialog.ShowAsync();
        await cancel.CancelAsync();
        timer.Stop();
        await offer;

        async Task RunOfferAsync()
        {
            try
            {
                LinkedDeviceRecord device = await messaging.OfferLinkAsync(secret, cancel.Token);
                Finish($"“{device.Name}” foi vinculado. A identidade, os contatos e as conversas já estão nele.");
            }
            catch (OperationCanceledException)
            {
                if (DateTimeOffset.Now >= expires)
                {
                    Finish("O código expirou. Para tentar de novo, crie outro código.");
                }
            }
            catch (Exception ex) when (ex is LinkFailedException or LinkSessionException or IOException or SocketException)
            {
                Finish(Describe(ex));
            }
        }
    }

    /// <summary>On a device without an identity: reads a code and receives the identity.</summary>
    public static async Task ShowJoinAsync(XamlRoot root, MessagingService messaging)
    {
        using var cancel = new CancellationTokenSource();
        var input = new TextBox
        {
            Header = "Código de vínculo",
            PlaceholderText = "XXXX XXXX XXXX XXXX XXXX XXXX XX",
            FontFamily = new FontFamily("Consolas"),
            CharacterCasing = CharacterCasing.Upper,
        };
        var ring = new ProgressRing { IsActive = false, Width = 20, Height = 20, Visibility = Visibility.Collapsed };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var content = new StackPanel
        {
            Spacing = 12,
            MaxWidth = 440,
            Children =
            {
                Paragraph("Este dispositivo recebe a identidade, os contatos e as conversas de outro dispositivo seu. No outro, abra Configurações → Conta e segurança → Vincular novo dispositivo para ver o código. Os dois precisam estar na mesma rede Wi-Fi."),
                input,
                StatusRow(ring, status),
            },
        };

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = "Usar código de vínculo",
            Content = content,
            PrimaryButtonText = "Vincular",
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Primary,
        };

        bool linked = false;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            // Keep the dialog open: it shows the progress and the result.
            args.Cancel = true;
            if (linked)
            {
                return;
            }

            if (!LinkSecret.TryParse(input.Text, out LinkSecret? secret) || secret is null)
            {
                status.Text = "Código inválido. Confira as 26 letras e números mostrados no outro dispositivo.";
                return;
            }

            input.IsEnabled = false;
            dialog.IsPrimaryButtonEnabled = false;
            ring.IsActive = true;
            ring.Visibility = Visibility.Visible;
            status.Text = "Procurando o outro dispositivo na rede… Se o Windows perguntar, permita o acesso do Carrier às redes privadas.";
            cancel.CancelAfter(CodeLifetime);
            try
            {
                string from = await messaging.JoinLinkAsync(secret, cancel.Token);
                linked = true;
                status.Text = $"Pronto: a identidade, os contatos e as conversas de “{from}” estão neste dispositivo.";
                dialog.PrimaryButtonText = string.Empty;
                dialog.CloseButtonText = "Fechar";
            }
            catch (OperationCanceledException)
            {
                status.Text = "O outro dispositivo não apareceu na rede. Confira se os dois estão no mesmo Wi-Fi e se o código ainda vale.";
            }
            catch (Exception ex) when (ex is LinkFailedException or LinkSessionException or IOException or SocketException or InvalidOperationException)
            {
                status.Text = Describe(ex);
            }
            finally
            {
                ring.IsActive = false;
                ring.Visibility = Visibility.Collapsed;
                if (!linked)
                {
                    input.IsEnabled = true;
                    dialog.IsPrimaryButtonEnabled = true;
                }
            }
        };

        await dialog.ShowAsync();
        await cancel.CancelAsync();
    }

    private static TextBlock Paragraph(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    /// <summary>A progress ring beside a status line that wraps (a horizontal StackPanel would not let it wrap).</summary>
    private static Grid StatusRow(ProgressRing ring, TextBlock status)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ring.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(status, 1);
        row.Children.Add(ring);
        row.Children.Add(status);
        return row;
    }

    private static string Describe(Exception ex) => ex switch
    {
        LinkFailedException { Refusal: LinkRefusal.NoFreeDeviceIndex } => "Esta identidade já está em 8 dispositivos, o máximo.",
        LinkFailedException { Refusal: LinkRefusal.HasIdentity } => "O outro dispositivo já tem uma identidade.",
        LinkFailedException { Refusal: LinkRefusal.WrongRoleOrVersion } => "O outro dispositivo usa uma versão incompatível do Carrier. Atualize os dois.",
        LinkFailedException => "A porta de rede deste código está ocupada. Crie outro código.",
        SocketException socket => string.Format(CultureInfo.InvariantCulture, "Não foi possível usar a rede ({0}).", socket.SocketErrorCode),
        InvalidOperationException => "Este dispositivo já tem uma identidade.",
        _ => "A conexão com o outro dispositivo falhou. Tente de novo com um código novo.",
    };
}
