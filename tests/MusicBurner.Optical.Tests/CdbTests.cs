using System.Globalization;
using MusicBurner.Optical.Mmc;

namespace MusicBurner.Optical.Tests;

public class CdbTests
{
    [Fact]
    public void Cdb_Write10_EncodesNegativeLbaAsTwosComplement()
    {
        // MMC-6 §6.44 WRITE(10): bytes 2–5 = LBA (signed, two's complement for the lead-in), bytes 7–8 = length.
        var cdb = Cdb.Write10(-11634, 1);

        cdb.Should().HaveCount(10);
        cdb[0].Should().Be(0x2A);
        cdb[2..6].Should().Equal(0xFF, 0xFF, 0xD2, 0x8E);
        cdb[7..9].Should().Equal(0x00, 0x01);
    }

    [Fact]
    public void Cdb_ReadCd_SetsExpectedSectorTypeAnyAndUserData()
    {
        // MMC-6 §6.15 READ CD: byte 1 bits 2–4 expected sector type (000b any), byte 9 bit 4 User Data,
        // bits 1–2 C2 Error Information (01b = 294 bytes of C2 error bits).
        var plain = Cdb.ReadCd(1000, 27, c2: false);
        var withC2 = Cdb.ReadCd(1000, 27, c2: true);

        plain.Should().HaveCount(12);
        plain[0].Should().Be(0xBE);
        plain[1].Should().Be(0x00);
        plain[9].Should().Be(0x10);
        withC2[9].Should().Be(0x12);
        plain[2..6].Should().Equal(0x00, 0x00, 0x03, 0xE8);
        plain[6..9].Should().Equal(0x00, 0x00, 27);
    }

    [Fact]
    public void Cdb_SendCueSheet_Uses24BitLengthInBytes6To8()
    {
        // MMC-6 §6.33 SEND CUE SHEET: bytes 6–8 = cue sheet size.
        var cdb = Cdb.SendCueSheet(0x012345);

        cdb.Should().Equal(0x5D, 0, 0, 0, 0, 0, 0x01, 0x23, 0x45, 0);
    }

    [Fact]
    public void Cdb_Blank_MinimalType()
    {
        // MMC-6 §6.2 BLANK: byte 1 bits 0–2 blanking type, 001b = minimally blank the disc.
        Cdb.Blank(1).Should().Equal(0xA1, 0x01, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
    }

    [Fact]
    public void Cdb_SetCdSpeed_KbpsBigEndian()
    {
        // MMC-6 §6.37 SET CD SPEED: bytes 2–3 read speed, 4–5 write speed (kB/s, FFFFh = maximum).
        Cdb.SetCdSpeed(0xFFFF, 4234).Should().Equal(0xBB, 0, 0xFF, 0xFF, 0x10, 0x8A, 0, 0, 0, 0, 0, 0);
    }

    [Fact]
    public void Cdb_GetPerformance_WriteSpeedType()
    {
        // MMC-6 §6.8 GET PERFORMANCE: bytes 8–9 maximum descriptors, byte 10 type (03h = write speed).
        var cdb = Cdb.GetPerformanceWriteSpeed(32);

        cdb.Should().HaveCount(12);
        cdb[0].Should().Be(0xAC);
        cdb[8..10].Should().Equal(0x00, 0x20);
        cdb[10].Should().Be(0x03);
    }

    [Fact]
    public void Cdb_ModeSelect10_SetsPageFormat()
    {
        // SPC-4 §6.11 MODE SELECT(10): byte 1 bit 4 PF, bytes 7–8 parameter list length.
        Cdb.ModeSelect10(60).Should().Equal(0x55, 0x10, 0, 0, 0, 0, 0, 0x00, 60, 0);
    }

    [Fact]
    public void Cdb_ReadAtip_Format4()
    {
        // MMC-6 §6.26 READ TOC/PMA/ATIP: byte 1 bit 1 MSF, byte 2 bits 0–3 format (0100b = ATIP).
        var cdb = Cdb.ReadToc(format: 4, track: 0, msf: true, allocation: 28);

        cdb.Should().Equal(0x43, 0x02, 0x04, 0, 0, 0, 0, 0x00, 28, 0);
    }

    [Theory]
    [InlineData(true, 0x02)]
    [InlineData(false, 0x03)]
    public void Cdb_StartStop_EjectOrLoad(bool eject, byte byte4)
    {
        // SBC-3 §5.20 START STOP UNIT: byte 4 bit 1 LoEj, bit 0 Start.
        Cdb.StartStopUnit(eject)[4].Should().Be(byte4);
    }

    [Fact]
    public void Cdb_OtherCommands_HaveExpectedOpcodesAndLengths()
    {
        Cdb.TestUnitReady().Should().Equal(0, 0, 0, 0, 0, 0);
        Cdb.RequestSense(18).Should().Equal(0x03, 0, 0, 0, 18, 0);
        Cdb.Inquiry(96).Should().Equal(0x12, 0, 0, 0, 96, 0);
        Cdb.GetConfiguration(0x002E, 2, 1024).Should().Equal(0x46, 0x02, 0x00, 0x2E, 0, 0, 0, 0x04, 0x00, 0);
        Cdb.ReadDiscInformation(34).Should().Equal(0x51, 0, 0, 0, 0, 0, 0, 0, 34, 0);
        Cdb.ModeSense10(0x05, 512).Should().Equal(0x5A, 0x08, 0x05, 0, 0, 0, 0, 0x02, 0x00, 0);
        Cdb.SendOpcInformation().Should().Equal(0x54, 0x01, 0, 0, 0, 0, 0, 0, 0, 0);
        Cdb.PreventAllowMediumRemoval(true).Should().Equal(0x1E, 0, 0, 0, 1, 0);
        Cdb.PreventAllowMediumRemoval(false).Should().Equal(0x1E, 0, 0, 0, 0, 0);
        Cdb.ReadBufferCapacity(12).Should().Equal(0x5C, 0, 0, 0, 0, 0, 0, 0, 12, 0);
        Cdb.SynchronizeCache().Should().Equal(0x35, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        Cdb.GetEventStatusNotification(0x10, 8).Should().Equal(0x4A, 0x01, 0, 0, 0x10, 0, 0, 0, 8, 0);
    }

    [Fact]
    public void Msf_ToLba_HandlesLeadInWrap()
    {
        Msf.ToLba(0, 2, 0).Should().Be(0);
        Msf.ToLba(79, 59, 74).Should().Be(359849);
        Msf.ToLba(97, 26, 66).Should().Be(-11634);
        Msf.FromLba(-150).Should().Be((0, 0, 0));
        Msf.FromLba(975).Should().Be((0, 15, 0));
    }

    [Fact]
    public void SenseText_MediumNotPresent_Spanish()
    {
        var text = SenseText.Describe(new MmcSense(2, 0x3A, 0), CultureInfo.GetCultureInfo("es-ES"));

        text.Should().Contain("No hay disco");
    }

    [Fact]
    public void SenseText_MediumNotPresent_DefaultCultureIsSpanishUnlessEnglish()
    {
        var old = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("es-ES");
            SenseText.Describe(new MmcSense(2, 0x3A, 0)).Should().Contain("No hay disco");
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            SenseText.Describe(new MmcSense(2, 0x3A, 0)).Should().Contain("No disc");
        }
        finally
        {
            CultureInfo.CurrentUICulture = old;
        }
    }

    [Fact]
    public void SenseText_Unknown_FallsBackToSenseKeyAndShowsCodes()
    {
        var text = SenseText.Describe(new MmcSense(3, 0x99, 0x42), CultureInfo.GetCultureInfo("es-ES"));

        text.Should().Contain("03/99/42");
        text.Should().Contain("medio");
    }

    [Fact]
    public void SenseData_ParsesFixedAndDescriptorFormats()
    {
        byte[] fixedFormat = [0x70, 0, 0x02, 0, 0, 0, 0, 10, 0, 0, 0, 0, 0x3A, 0x01, 0, 0, 0, 0];
        byte[] descriptor = [0x72, 0x05, 0x24, 0x00, 0, 0, 0, 0];

        SenseData.Parse(fixedFormat).Should().Be(new MmcSense(2, 0x3A, 1));
        SenseData.Parse(descriptor).Should().Be(new MmcSense(5, 0x24, 0));
    }

    [Fact]
    public void MmcDevice_FailedCommand_ThrowsOpticalExceptionWithSenseText()
    {
        var t = new FakeTransport().On(0x00, FakeResponse.Check(2, 0x3A, 0));
        var dev = new MmcDevice(t);

        var act = () => dev.TestUnitReady();

        var ex = act.Should().Throw<OpticalException>().Which;
        ex.Sense.Should().Be(new MmcSense(2, 0x3A, 0));
        ex.Message.Should().Be(SenseText.Describe(new MmcSense(2, 0x3A, 0)));
    }

    [Fact]
    public void MmcDevice_ModeSelect_PrependsHeaderAndClearsPsBit()
    {
        var t = new FakeTransport();
        var dev = new MmcDevice(t);
        byte[] page = [0x85, 0x02, 0x02, 0x00];

        dev.ModeSelect(page);

        var call = t.Calls.Single();
        call.Cdb.Should().Equal(Cdb.ModeSelect10(12));
        call.DataOut.Should().Equal(0, 0, 0, 0, 0, 0, 0, 0, 0x05, 0x02, 0x02, 0x00);
    }

    [Fact]
    public void MmcDevice_ModeSense_ReturnsPageAfterHeaderAndBlockDescriptors()
    {
        var t = SyntheticDrive.BlankCdr();

        var page = new MmcDevice(t).ModeSense(0x05);

        page.Should().HaveCount(0x34);
        (page[0] & 0x3F).Should().Be(0x05);
        page[1].Should().Be(0x32);
    }

    [Fact]
    public void MmcDevice_ReadBufferCapacity_ParsesLengthAndBlank()
    {
        var t = new FakeTransport().On(0x5C, SyntheticDrive.BufferCapacity(1000, 250));

        var cap = new MmcDevice(t).ReadBufferCapacity();

        cap.Should().Be(new BufferCapacity(1000, 250));
    }

    [Fact]
    public void MmcDevice_RequestSense_ParsesFixedSense()
    {
        byte[] sense = [0x70, 0, 0x03, 0, 0, 0, 0, 10, 0, 0, 0, 0, 0x0C, 0x09, 0, 0, 0, 0];
        var t = new FakeTransport().On(0x03, sense);

        new MmcDevice(t).RequestSense().Should().Be(new MmcSense(3, 0x0C, 0x09));
    }

    [Fact]
    public void MmcDevice_RecoveredError_IsSuccessAndReturnsData()
    {
        // SPC-4: sense key 1h RECOVERED ERROR — the command completed after drive-internal recovery.
        var t = new FakeTransport().On(0x51, FakeResponse.Recovered(0x17, 0x01, SyntheticDrive.DiscInformation()));

        var di = new MmcDevice(t).ReadDiscInformation();

        di.Should().HaveCount(34);
        di[21].Should().Be(SyntheticDrive.LeadOutMsf.M);
    }

    [Fact]
    public void MmcDevice_FailureWithZeroSense_HasNoSense()
    {
        var t = new FakeTransport().On(0x00, new FakeResponse(null, default(MmcSense)));

        var act = () => new MmcDevice(t).TestUnitReady();

        act.Should().Throw<OpticalException>().Which.Sense.Should().BeNull();
    }

    [Fact]
    public void FakeTransport_ZeroFilledFixtureSense_IsSuccess()
    {
        var t = FakeTransport.FromJson("""{ "cdb": "000000000000", "dataIn": "", "sense": "700000000000000A00000000000000000000" }""");

        new MmcDevice(t).TestUnitReady();
    }

    [Fact]
    public void Msf_LeadOutAddresses_DoNotWrapIntoLeadIn()
    {
        Msf.ToLba(90, 0, 0, leadInWrap: false).Should().Be(404_850);
        Msf.ToLba(90, 0, 0).Should().Be(404_850 - 450_000);
    }

    [Fact]
    public void FakeTransport_LoadsJsonFixtureFormat()
    {
        const string json = """
            [
              { "cdb": "00 00 00 00 00 00", "dataIn": "", "sense": "70 00 02 00 00 00 00 0a 00 00 00 00 3a 00 00 00 00 00" },
              { "cdb": "51000000000000000800 ", "dataIn": "0020000101010100", "sense": "" }
            ]
            """;
        var t = FakeTransport.FromJson(json);
        var dev = new MmcDevice(t);

        var tur = () => dev.TestUnitReady();
        tur.Should().Throw<OpticalException>().Which.Sense.Should().Be(new MmcSense(2, 0x3A, 0));

        // Recorded with an 8-byte allocation; replays for any READ DISC INFORMATION by opcode/selector.
        var di = dev.ReadDiscInformation();
        di[0..4].Should().Equal(0x00, 0x20, 0x00, 0x01);
        t.Opcodes.Should().Equal(0x00, 0x51);
    }

    [Fact]
    public void FakeTransport_ThrowOnNthCall()
    {
        var t = new FakeTransport().ThrowOnCall(2);
        var dev = new MmcDevice(t);

        dev.TestUnitReady();
        var act = () => dev.TestUnitReady();

        act.Should().Throw<IOException>();
    }
}
