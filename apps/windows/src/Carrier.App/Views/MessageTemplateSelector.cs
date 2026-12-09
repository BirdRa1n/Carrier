using Carrier.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Carrier.App.Views;

public sealed partial class MessageTemplateSelector : DataTemplateSelector
{
    public DataTemplate? IncomingText { get; set; }

    public DataTemplate? OutgoingText { get; set; }

    public DataTemplate? IncomingImage { get; set; }

    public DataTemplate? OutgoingImage { get; set; }

    public DataTemplate? IncomingVoice { get; set; }

    public DataTemplate? OutgoingVoice { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item switch
    {
        MessageViewModel { Kind: MessageKind.Voice, IsOutgoing: true } => OutgoingVoice,
        MessageViewModel { Kind: MessageKind.Voice } => IncomingVoice,
        MessageViewModel { Kind: MessageKind.Image, IsOutgoing: true } => OutgoingImage,
        MessageViewModel { Kind: MessageKind.Image } => IncomingImage,
        MessageViewModel { IsOutgoing: true } => OutgoingText,
        _ => IncomingText,
    };

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}
