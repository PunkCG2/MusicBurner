using MusicBurner.Core.Metadata;

namespace MusicBurner.App.ViewModels;

/// <summary>What the release picker shows (CD rip design §5.1).</summary>
/// <param name="Releases">The editions, in the order of the lookup; the picker adds "None (type the names)" after them.</param>
/// <param name="Current">The edition applied now ("Change…"), preselected; null when none is applied.</param>
/// <param name="AreSuggestions">
/// The editions are approximate matches found by the TOC, not by the Disc ID: the picker says so and preselects "None".
/// </param>
public sealed record ReleasePickRequest(IReadOnlyList<MbRelease> Releases, MbRelease? Current, bool AreSuggestions)
{
    /// <summary>Index of the line selected when the picker opens; <c>Releases.Count</c> is "None".</summary>
    public int InitialIndex
    {
        get
        {
            if (Current is { } current)
            {
                for (var i = 0; i < Releases.Count; i++)
                {
                    if (ReferenceEquals(Releases[i], current) || Releases[i].Id == current.Id) return i;
                }
            }

            return AreSuggestions ? Releases.Count : 0;
        }
    }
}

/// <summary>The user's answer in the release picker (OK); a null answer is Cancel (Esc, the window's X).</summary>
/// <param name="Release">The chosen edition, or null for the "None (type the names)" line.</param>
public sealed record ReleasePick(MbRelease? Release)
{
    /// <summary>The "None (type the names)" line.</summary>
    public static ReleasePick None { get; } = new((MbRelease?)null);
}
