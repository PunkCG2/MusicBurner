using MusicBurner.Core.Model;

namespace MusicBurner.Core.Tests.Model;

public class InheritanceTests
{
    private static (BurnProject Project, TrackItem Track) NewProject()
    {
        var p = new BurnProject();
        var t = new TrackItem { SourcePath = "a.flac" };
        p.Tracks.Add(t);
        p.Disc.Values[CdTextField.Performer] = "Disc Artist";
        p.Disc.Values[CdTextField.Genre] = "Rock";
        p.Disc.Values[CdTextField.Isrc] = "SHOULD-NOT-INHERIT";
        return (p, t);
    }

    [Fact]
    public void Effective_OwnNull_ReturnsDiscValue()
    {
        var (p, t) = NewProject();
        t.Own[CdTextField.Performer] = null;

        p.Effective(t, CdTextField.Performer).Should().Be("Disc Artist");
        p.Effective(t, CdTextField.Title).Should().BeNull();
    }

    [Fact]
    public void Effective_OwnSet_ReturnsOwn()
    {
        var (p, t) = NewProject();
        t.Own[CdTextField.Performer] = "Guest";

        p.Effective(t, CdTextField.Performer).Should().Be("Guest");
    }

    [Fact]
    public void ClearOwn_RevertsToInherited()
    {
        var (p, t) = NewProject();
        t.Own[CdTextField.Performer] = "Guest";

        t.Own.Remove(CdTextField.Performer);

        p.Effective(t, CdTextField.Performer).Should().Be("Disc Artist");
    }

    [Fact]
    public void Effective_Isrc_NeverFallsBackToDisc()
    {
        var (p, t) = NewProject();

        p.Effective(t, CdTextField.Isrc).Should().BeNull();
        t.Own[CdTextField.Isrc] = "USABC2400001";
        p.Effective(t, CdTextField.Isrc).Should().Be("USABC2400001");
    }

    [Fact]
    public void Effective_DiscOnlyField_ReturnsDiscValueEvenIfOwnSet()
    {
        var (p, t) = NewProject();
        t.Own[CdTextField.Genre] = "Jazz";

        p.Effective(t, CdTextField.Genre).Should().Be("Rock");
    }
}
