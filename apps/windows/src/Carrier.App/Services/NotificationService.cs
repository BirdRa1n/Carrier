using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace Carrier.App.Services;

/// <summary>
/// Windows notifications (toasts) for new messages, failed deliveries, device alerts and updates.
/// Nothing is shown while the user is already looking at what the notification would announce.
/// </summary>
public sealed class NotificationService
{
    private const string ContactArgument = "contact";

    private readonly SettingsStore _settings;
    private readonly HashSet<Guid> _failuresShown = [];
    private bool _registered;

    public NotificationService(SettingsStore settings)
    {
        _settings = settings;
    }

    /// <summary>
    /// Raised (on a background thread) when the user clicks a notification; carries the contact's
    /// address for a message notification, <c>null</c> for the others.
    /// </summary>
    public event EventHandler<uint?>? Invoked;

    public bool Enabled
    {
        get => _settings.Current.Notifications;
        set
        {
            if (value != Enabled)
            {
                _settings.Update(s => s with { Notifications = value });
            }
        }
    }

    /// <summary>Registers this (unpackaged) app for notifications. Failures leave notifications off.</summary>
    public void Register()
    {
        try
        {
            AppNotificationManager manager = AppNotificationManager.Default;
            manager.NotificationInvoked += OnNotificationInvoked;
            manager.Register();
            _registered = true;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            _registered = false;
        }
    }

    public void Unregister()
    {
        if (_registered)
        {
            _registered = false;
            try
            {
                AppNotificationManager.Default.Unregister();
            }
            catch (COMException)
            {
                // Exiting anyway.
            }
        }
    }

    public void ShowMessage(MessageRecord message, string from)
    {
        string text = message.IsVoice ? $"🎤 {message.Summary}"
            : message.IsImage ? $"📷 {message.Summary}"
            : message.Text;
        Show(new AppNotificationBuilder()
            .AddArgument(ContactArgument, message.Contact.ToString("X8", CultureInfo.InvariantCulture))
            .AddText(from)
            .AddText(text));
    }

    /// <summary>Shown once per message, however often its failure is reported.</summary>
    public void ShowDeliveryFailed(MessageRecord message, string to)
    {
        if (!_failuresShown.Add(message.Id))
        {
            return;
        }

        string what = message.IsVoice ? "A mensagem de voz" : message.IsImage ? "A foto" : "A mensagem";
        Show(new AppNotificationBuilder()
            .AddArgument(ContactArgument, message.Contact.ToString("X8", CultureInfo.InvariantCulture))
            .AddText($"{what} para {to} não foi entregue")
            .AddText(message.Detail ?? "Abra a conversa para tentar de novo."));
    }

    public void ShowAlert(string title, string body) =>
        Show(new AppNotificationBuilder().AddText(title).AddText(body));

    private void Show(AppNotificationBuilder builder)
    {
        if (!_registered || !Enabled)
        {
            return;
        }

        try
        {
            AppNotificationManager.Default.Show(builder.BuildNotification());
        }
        catch (COMException)
        {
            // Notifications turned off in Windows, or Focus Assist: nothing to do.
        }
    }

    private void OnNotificationInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args)
    {
        uint? contact = args.Arguments.TryGetValue(ContactArgument, out string? hex)
            && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint address)
                ? address
                : null;
        Invoked?.Invoke(this, contact);
    }
}
