using System.Globalization;
using MusicBurner.App.Fakes;
using MusicBurner.App.Settings;
using MusicBurner.App.ViewModels;

namespace MusicBurner.App.Tests;

public sealed class SpeedOptionsTests
{
    [Fact]
    public void FromDrive_24_16_10_Default16_Labels()
    {
        var (items, def) = SpeedOption.FromDrive([24, 16, 10]);

        items.Should().Equal(
            new SpeedOption(10, SpeedOption.SafestKey),
            new SpeedOption(16, SpeedOption.RecommendedKey),
            new SpeedOption(24, SpeedOption.MaxKey));
        def.X.Should().Be(16);
        items.Select(i => i.Short).Should().Equal("10x", "16x", "24x");
    }

    [Fact]
    public void FromDrive_No16_DefaultsToNearestBelow()
    {
        var (items, def) = SpeedOption.FromDrive([24, 12, 8]);

        def.Should().Be(new SpeedOption(12, SpeedOption.RecommendedKey));
        items.Select(i => i.LabelKey).Should().Equal(SpeedOption.SafestKey, SpeedOption.RecommendedKey, SpeedOption.MaxKey);
    }

    [Fact]
    public void FromDrive_SingleSpeed_LabelRecommended()
    {
        var (items, def) = SpeedOption.FromDrive([24]);

        items.Should().ContainSingle().Which.Should().Be(new SpeedOption(24, SpeedOption.RecommendedKey));
        def.X.Should().Be(24); // nothing at or below 16: the lowest is used
    }

    [Fact]
    public void FromDrive_Unsorted_Duplicates_MiddleUnlabeled()
    {
        var (items, def) = SpeedOption.FromDrive([48, 4, 16, 16, 24, 8]);

        items.Select(i => i.X).Should().Equal(4, 8, 16, 24, 48);
        items.Select(i => i.LabelKey).Should().Equal(SpeedOption.SafestKey, "", SpeedOption.RecommendedKey, "", SpeedOption.MaxKey);
        def.X.Should().Be(16);
    }

    [Fact]
    public void FromDrive_NoSpeeds_UsesPreferred()
    {
        var (items, def) = SpeedOption.FromDrive([], 12);

        items.Should().ContainSingle();
        def.Should().Be(new SpeedOption(12, SpeedOption.RecommendedKey));
    }

    [Fact]
    public void Eject_DisabledWhileBurning()
    {
        var drive = new FakeDriveCommands();
        var bar = new ActionBarViewModel(new AppSettings(CultureInfo.InvariantCulture), drive) { HasDrive = true };

        bar.EjectCommand.CanExecute(null).Should().BeTrue();
        bar.EjectCommand.Execute(null);
        drive.EjectCount.Should().Be(1);

        bar.IsBurning = true;
        bar.EjectCommand.CanExecute(null).Should().BeFalse();
        bar.RecCommand.CanExecute(null).Should().BeFalse();
        bar.AddCommand.CanExecute(null).Should().BeFalse();

        bar.IsBurning = false;
        bar.EjectCommand.CanExecute(null).Should().BeTrue();
    }

    [Fact]
    public async Task Eject_Failure_RaisesActionFailedForTheUser()
    {
        var drive = new FakeDriveCommands { Failure = new MusicBurner.Optical.OpticalException("tray jammed") };
        var bar = new ActionBarViewModel(new AppSettings(CultureInfo.InvariantCulture), drive) { HasDrive = true };
        ActionFailedEventArgs? failed = null;
        bar.ActionFailed += (_, e) => failed = e;

        await bar.EjectCommand.ExecuteAsync(null);

        failed.Should().NotBeNull();
        failed!.MessageKey.Should().Be("EjectFailed");
        failed.Detail.Should().Contain("tray jammed");
        var loc = MusicBurner.App.Localization.Localizer.Instance;
        var previous = loc.Language;
        try
        {
            loc.Language = "es";
            loc["EjectFailed"].Should().Contain("bandeja");
            loc.Language = "en";
            loc["EjectFailed"].Should().Contain("tray");
            loc["ImportFailed"].Should().NotBe("ImportFailed");
            loc["ProjectActionFailed"].Should().NotBe("ProjectActionFailed");
            loc["RecFailed"].Should().NotBe("RecFailed");
        }
        finally
        {
            loc.Language = previous;
        }
    }

    [Fact]
    public void Eject_NoDriveOrNoCommands_Disabled()
    {
        var settings = new AppSettings(CultureInfo.InvariantCulture);
        new ActionBarViewModel(settings, new FakeDriveCommands()).EjectCommand.CanExecute(null).Should().BeFalse();
        new ActionBarViewModel(settings) { HasDrive = true }.EjectCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public void ActionBar_SpeedsFromDrive_SelectsDefault_RecFollowsCanRecord()
    {
        var bar = new ActionBarViewModel(new AppSettings(CultureInfo.InvariantCulture));

        bar.SetDriveSpeeds([24, 16, 10]);

        bar.Speeds.Select(s => s.Value.X).Should().Equal(10, 16, 24);
        bar.SelectedSpeedX.Should().Be(16);
        bar.RecCommand.CanExecute(null).Should().BeFalse();
        bar.CanRecord = true;
        bar.RecCommand.CanExecute(null).Should().BeTrue();
    }
}
