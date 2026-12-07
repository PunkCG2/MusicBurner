using MusicBurner.Core.Rip;

namespace MusicBurner.Core.Tests.Rip;

public class EncodeSettingsTests
{
    [Fact]
    public void Validated_rejects_out_of_range()
    {
        var flac = () => new EncodeSettings(RipFormat.Flac, FlacLevel: 9).Validated();
        var vbr = () => new EncodeSettings(RipFormat.Mp3, Mp3VbrQuality: 10).Validated();
        var cbr = () => new EncodeSettings(RipFormat.Mp3, Mp3Mode: Mp3Mode.Cbr, Mp3CbrKbps: 300).Validated();
        var negative = () => new EncodeSettings(RipFormat.Flac, FlacLevel: -1).Validated();

        flac.Should().Throw<ArgumentOutOfRangeException>();
        vbr.Should().Throw<ArgumentOutOfRangeException>();
        cbr.Should().Throw<ArgumentOutOfRangeException>();
        negative.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Validated_accepts_defaults_and_limits()
    {
        var defaults = new EncodeSettings(RipFormat.Flac);
        defaults.Validated().Should().BeSameAs(defaults);
        defaults.FlacLevel.Should().Be(4);
        defaults.Mp3Mode.Should().Be(Mp3Mode.Cbr);
        defaults.Mp3VbrQuality.Should().Be(0);
        defaults.Mp3CbrKbps.Should().Be(192);

        new EncodeSettings(RipFormat.Flac, FlacLevel: 0).Validated();
        new EncodeSettings(RipFormat.Mp3, Mp3Mode: Mp3Mode.Vbr, Mp3VbrQuality: 9).Validated();
        foreach (var kbps in EncodeSettings.CbrBitrates)
        {
            new EncodeSettings(RipFormat.Mp3, Mp3Mode: Mp3Mode.Cbr, Mp3CbrKbps: kbps).Validated();
        }

        EncodeSettings.CbrBitrates.Should().Equal(128, 160, 192, 224, 256, 320);
    }

    [Fact]
    public void Extension_by_format()
    {
        new EncodeSettings(RipFormat.Flac).Extension.Should().Be(".flac");
        new EncodeSettings(RipFormat.Mp3).Extension.Should().Be(".mp3");
    }

    [Fact]
    public void EstimateBytes_flac_and_mp3()
    {
        const long sectors = 75 * 60;

        new EncodeSettings(RipFormat.Flac).EstimateBytes(sectors).Should().Be(6_350_400);
        new EncodeSettings(RipFormat.Mp3).EstimateBytes(sectors).Should().Be(1_440_000, "the default is CBR 192");
        new EncodeSettings(RipFormat.Mp3, Mp3Mode: Mp3Mode.Cbr, Mp3CbrKbps: 320).EstimateBytes(sectors).Should().Be(2_400_000);
        new EncodeSettings(RipFormat.Mp3, Mp3Mode: Mp3Mode.Vbr, Mp3VbrQuality: 0).EstimateBytes(sectors).Should().Be(1_837_500);
        new EncodeSettings(RipFormat.Mp3, Mp3Mode: Mp3Mode.Vbr, Mp3VbrQuality: 9).EstimateBytes(sectors).Should().Be(65 * 60 * 1000 / 8);
    }
}
