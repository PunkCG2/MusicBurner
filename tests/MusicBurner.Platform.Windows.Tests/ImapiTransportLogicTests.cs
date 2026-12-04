using MusicBurner.Optical;

namespace MusicBurner.Platform.Windows.Tests;

/// <summary>Hardware-free tests of the HRESULT/sense/timeout mapping in <see cref="ImapiTransport"/>.</summary>
public class ImapiTransportLogicTests
{
    private static byte[] FixedSense(byte key, byte asc, byte ascq)
    {
        var s = new byte[18];
        s[0] = 0x70;
        s[2] = key;
        s[7] = 10;
        s[12] = asc;
        s[13] = ascq;
        return s;
    }

    [Fact]
    public void Interpret_SOk_IsOk()
    {
        var r = ImapiTransport.Interpret(0, new byte[18], 36, 0x12);
        r.Should().Be(new MmcResult(true, default, 36));
    }

    [Fact]
    public void Interpret_HasSenseDataSuccessCode_ReturnsNotOkWithSense()
    {
        var r = ImapiTransport.Interpret(0x00AA0200, FixedSense(0x02, 0x3A, 0x01), 0, 0x00);
        r.Ok.Should().BeFalse();
        r.Sense.Should().Be(new MmcSense(0x02, 0x3A, 0x01));
    }

    [Fact]
    public void Interpret_ErrorHResultWithSense_ReturnsNotOk()
    {
        var r = ImapiTransport.Interpret(unchecked((int)0xC0AA0202), FixedSense(0x05, 0x24, 0x00), 0, 0xBE);
        r.Ok.Should().BeFalse();
        r.Sense.Should().Be(new MmcSense(0x05, 0x24, 0x00));
    }

    [Fact]
    public void Interpret_ErrorHResultWithoutSense_Throws()
    {
        var act = () => ImapiTransport.Interpret(unchecked((int)0xC0AA020D), new byte[18], 0, 0xBE);
        act.Should().Throw<OpticalException>().Which.Sense.Should().BeNull();
    }

    [Fact]
    public void Interpret_HasSenseDataWithEmptySense_Throws()
    {
        var act = () => ImapiTransport.Interpret(0x00AA0200, new byte[18], 36, 0x12);
        act.Should().Throw<OpticalException>();
    }

    [Fact]
    public void Interpret_OtherSuccessCodeWithoutSense_Throws()
    {
        var act = () => ImapiTransport.Interpret(0x00000001, new byte[18], 36, 0x12);
        act.Should().Throw<OpticalException>();
    }

    [Fact]
    public void Interpret_RecoveredError_IsOkWithSenseAndBytes()
    {
        var r = ImapiTransport.Interpret(0x00AA0200, FixedSense(0x01, 0x17, 0x01), 2352, 0xBE);
        r.Should().Be(new MmcResult(true, new MmcSense(0x01, 0x17, 0x01), 2352));
    }

    [Fact]
    public void Interpret_RecoveredErrorOnDataOut_KeepsSentBytes()
    {
        const int hasSense = 0x00AA0200;
        var sent = ImapiTransport.SentBytes(hasSense, 65536);

        var r = ImapiTransport.Interpret(hasSense, FixedSense(0x01, 0x0C, 0x00), sent, 0x2A);

        r.Should().Be(new MmcResult(true, new MmcSense(0x01, 0x0C, 0x00), 65536));
    }

    [Fact]
    public void SentBytes_FailureHResult_IsZero()
    {
        ImapiTransport.SentBytes(unchecked((int)0xC0AA0202), 65536).Should().Be(0);
        ImapiTransport.SentBytes(0, 2352).Should().Be(2352);
    }

    [Fact]
    public void Interpret_CheckCondition_ReportsZeroBytes()
    {
        var r = ImapiTransport.Interpret(0x00AA0200, FixedSense(0x03, 0x11, 0x00), 4704, 0xBE);
        r.Ok.Should().BeFalse();
        r.BytesTransferred.Should().Be(0);
    }

    [Theory]
    [InlineData(65537, 0)]
    [InlineData(0, 65537)]
    public void ValidateExecuteArgs_OverMaxTransfer_Throws(int inLength, int outLength)
    {
        var act = () => ImapiTransport.ValidateExecuteArgs(10, inLength, outLength, 65536);
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void ValidateExecuteArgs_AtMaxTransfer_DoesNotThrow()
    {
        var act = () => ImapiTransport.ValidateExecuteArgs(12, 65536, 0, 65536);
        act.Should().NotThrow();
    }

    [Fact]
    public void TryParseSense_DescriptorFormat()
    {
        byte[] s = [0x72, 0x03, 0x11, 0x05, 0, 0, 0, 0];
        ImapiTransport.TryParseSense(s, out var parsed).Should().BeTrue();
        parsed.Should().Be(new MmcSense(0x03, 0x11, 0x05));
    }

    [Theory]
    [InlineData(0, 1u)]
    [InlineData(100, 1u)]
    [InlineData(1000, 1u)]
    [InlineData(1001, 2u)]
    [InlineData(30000, 30u)]
    public void TimeoutSeconds_RoundsUp(int milliseconds, uint expected)
    {
        ImapiTransport.TimeoutSeconds(TimeSpan.FromMilliseconds(milliseconds)).Should().Be(expected);
    }

    [Theory]
    [InlineData(0u, 65536)]
    [InlineData(65536u, 65536)]
    [InlineData(131072u, 65536)]
    [InlineData(61440u, 61440)]
    public void ComputeMaxTransfer_CapsAt64K(uint reported, int expected)
    {
        ImapiTransport.ComputeMaxTransfer(reported).Should().Be(expected);
    }

    [Fact]
    public void FormatDisplayName_VendorProductVolume()
    {
        ImapiDriveWatcher.FormatDisplayName("HL-DT-ST", "DVD+-RW GU90N  ", "F:\\", "id")
            .Should().Be("HL-DT-ST DVD+-RW GU90N (F:\\)");
        ImapiDriveWatcher.FormatDisplayName("HL-DT-ST", "DVD+-RW GU90N", null, "id")
            .Should().Be("HL-DT-ST DVD+-RW GU90N");
    }

    [Fact]
    public void FormatDisplayName_LookupsFailed_FallsBackToUniqueId()
    {
        ImapiDriveWatcher.FormatDisplayName(null, null, null, "\\\\?\\usbstor#cdrom")
            .Should().Be("\\\\?\\usbstor#cdrom");
        ImapiDriveWatcher.FormatDisplayName(null, null, "F:\\", "uid")
            .Should().Be("uid (F:\\)");
    }

    [Theory]
    [InlineData(unchecked((int)0x80004005), null, true)]
    [InlineData(unchecked((int)0x80004005), "", true)]
    [InlineData(unchecked((int)0xC0AA0210), "", true)]
    [InlineData(unchecked((int)0x80004005), "OtherBurner", false)]
    [InlineData(unchecked((int)0xC0AA0210), "OtherBurner", false)]
    [InlineData(unchecked((int)0x80070005), "", false)]
    [InlineData(unchecked((int)0xC0AA0202), null, false)]
    public void ShouldForceExclusive_OnlyForAnonymousLock(int hr, string? owner, bool expected)
    {
        ImapiTransport.ShouldForce(hr, owner).Should().Be(expected);
    }
}
