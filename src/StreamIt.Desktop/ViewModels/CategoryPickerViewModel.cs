using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StreamIt.Engine.Twitch;

namespace StreamIt.Desktop.ViewModels;

/// <summary>A picked Twitch category; a null category means the fallback.</summary>
public sealed record CategoryChoice(TwitchCategory? Category);

/// <summary>Searches Twitch's categories by name, for picking one.</summary>
public partial class CategoryPickerViewModel(TwitchViewModel twitch, string heading, bool offersFallback) : ViewModelBase
{
    public string Heading => heading;

    /// <summary>Whether "the fallback category" is a choice, as it is for a source or a video.</summary>
    public bool OffersFallback => offersFallback;

    public string FallbackText => $"Use the fallback category ({twitch.FallbackName})";

    [ObservableProperty]
    private string _query = "";

    [ObservableProperty]
    private TwitchCategory? _selected;

    [ObservableProperty]
    private string? _problem;

    public ObservableCollection<TwitchCategory> Results { get; } = [];

    [RelayCommand]
    private async Task SearchAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(Query))
            return;

        Problem = null;
        try
        {
            var found = await twitch.SearchAsync(Query.Trim(), ct);
            Results.Clear();
            foreach (var category in found)
                Results.Add(category);
            Selected = Results.FirstOrDefault();
            if (Results.Count is 0)
                Problem = $"Twitch has no category like \"{Query.Trim()}\".";
        }
        catch (TwitchException exception)
        {
            Problem = exception.Failure is TwitchFailure.SignInInvalid ? "Sign in to Twitch to search its categories." : exception.Message;
        }
    }
}
