using Carrier.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Carrier.App.Views;

public sealed partial class MessageTemplateSelector : DataTemplateSelector
{
    public DataTemplate? IncomingText { get; set; }

    public DataTemplate? OutgoingText { get; set; }

    public DataTemplate? IncomingImage { get; set; }

    public DataTemplate? OutgoingTransfer { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item switch
    {
        MessageViewModel { Kind: MessageKind.Transfer } => OutgoingTransfer,
        MessageViewModel { Kind: MessageKind.Image } => IncomingImage,
        MessageViewModel { IsOutgoing: true } => OutgoingText,
        _ => IncomingText,
    };

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}
