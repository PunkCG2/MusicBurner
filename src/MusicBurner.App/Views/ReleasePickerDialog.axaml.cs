using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using MusicBurner.App.Localization;
using MusicBurner.Core.Metadata;

namespace MusicBurner.App.Views;

/// <summary>A line of the release picker: an edition, or "None" (<see cref="Release"/> null).</summary>
/// <param name="Label">What the line says.</param>
/// <param name="Release">The edition, or null for "None (type the names)".</param>
public sealed record ReleaseOption(string Label, MbRelease? Release);

/// <summary>
/// Release picker (CD rip design §5.1): shown when MusicBrainz returns more than one edition, or suggestions found by
/// the TOC, and by "Change…". Modal over the main window.
/// </summary>
public partial class ReleasePickerDialog : Window
{
    private MbRelease? _result;

    /// <summary>Designer constructor: no editions.</summary>
    public ReleasePickerDialog()
        : this([])
    {
    }

    /// <summary>Creates the picker over <paramref name="releases"/>; the first one is selected.</summary>
    public ReleasePickerDialog(IReadOnlyList<MbRelease> releases)
    {
        var loc = Localizer.Instance;
        Options = releases.Select(r => new ReleaseOption(Describe(r, loc), r))
                          .Append(new ReleaseOption(loc["RipPickerNone"], null))
                          .ToList();
        DataContext = this;
        AvaloniaXamlLoader.Load(this);
    }

    /// <summary>The lines: the editions, then "None".</summary>
    public IReadOnlyList<ReleaseOption> Options { get; }

    /// <summary>Shows the picker over <paramref name="owner"/>; the chosen edition, or null for "None" or Cancel.</summary>
    public static async Task<MbRelease?> PickAsync(Window owner, IReadOnlyList<MbRelease> releases)
    {
        var dialog = new ReleasePickerDialog(releases);
        await dialog.ShowDialog(owner);
        return dialog._result;
    }

    /// <summary><c>Album — Artist · GB · 1994 · CD · Label · cover ✓</c>: the parts MusicBrainz gave.</summary>
    public static string Describe(MbRelease r, Localizer loc)
    {
        ArgumentNullException.ThrowIfNull(r);
        ArgumentNullException.ThrowIfNull(loc);
        var year = r.Date is { Length: >= 4 } d ? d[..4] : null;
        var disc = r.DiscCount > 1 ? $"{loc["RipDisc"]} {r.DiscNumber}/{r.DiscCount}" : null;
        var parts = new[]
        {
            string.Join(" — ", new[] { r.Title, r.Artist }.Where(s => !string.IsNullOrWhiteSpace(s))),
            r.Country, year, r.Format, disc, r.Label, r.HasFrontCover ? loc["RipPickerCover"] : null,
        };
        return string.Join(" · ", parts.Where(s => !string.IsNullOrWhiteSpace(s)));
    }

    private void Accept()
    {
        var list = this.FindControl<ListBox>("List");
        _result = (list?.SelectedItem as ReleaseOption)?.Release;
        Close();
    }

    private void OnOk(object? sender, RoutedEventArgs e) => Accept();

    private void OnCancel(object? sender, RoutedEventArgs e)
    {
        _result = null;
        Close();
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e) => Accept();
}
