using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Streamit.Desktop.ViewModels;

namespace Streamit.Desktop.Views;

public partial class DestinationPanel : UserControl
{
    public DestinationPanel()
    {
        InitializeComponent();

        // A dropdown asks to bring its selected item into view, and the request bubbles out of the
        // dropdown into the page, which chases it and scrolls the page while the dropdown stays
        // where it was — leaving it floating away from the combo box. A request whose target isn't
        // really inside the page, as a dropdown's item isn't, is dropped before it gets that far.
        PageContent.AddHandler(Control.RequestBringIntoViewEvent, (_, args) =>
        {
            if (args.TargetObject is { } target && !PageContent.IsVisualAncestorOf(target))
                args.Handled = true;
        });
    }

    private SetupViewModel Model => (SetupViewModel)DataContext!;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is SetupViewModel setup)
            setup.PickCategory = (heading, offersFallback) => TopLevel.GetTopLevel(this) is Window owner
                ? CategoryPickerWindow.ShowAsync(owner, setup.Twitch, heading, offersFallback)
                : Task.FromResult<CategoryChoice?>(null);
    }

    private async void SignInToTwitch(object? sender, RoutedEventArgs args)
    {
        if (TopLevel.GetTopLevel(this) is Window owner)
            await TwitchSignInWindow.ShowAsync(owner, Model.Twitch);
    }
}
