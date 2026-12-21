using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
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
        {
            setup.PickCategory = (heading, offersFallback) => TopLevel.GetTopLevel(this) is Window owner
                ? CategoryPickerWindow.ShowAsync(owner, setup.Twitch, heading, offersFallback)
                : Task.FromResult<CategoryChoice?>(null);
            setup.PickFolder = async () =>
            {
                if (TopLevel.GetTopLevel(this) is not { } top)
                    return null;
                var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                {
                    Title = "Pick a folder for processed videos",
                });
                return folders.Count > 0 ? folders[0].Path.LocalPath : null;
            };
            setup.OpenFolder = async path =>
            {
                if (TopLevel.GetTopLevel(this) is { } top)
                    await top.Launcher.LaunchUriAsync(new Uri(path));
            };
        }
    }

    private async void SignInToTwitch(object? sender, RoutedEventArgs args)
    {
        if (TopLevel.GetTopLevel(this) is Window owner)
            await TwitchSignInWindow.ShowAsync(owner, Model.Twitch);
    }
}
