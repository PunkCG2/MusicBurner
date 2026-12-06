using MusicBurner.App.Localization;
using MusicBurner.App.Services;
using MusicBurner.Core.Model;
using MusicBurner.Optical;

namespace MusicBurner.App.Tests;

/// <summary>Burn reports: file name and status, text in both languages, startup cleanup.</summary>
public sealed class BurnReportTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 5, 14, 3, 22);
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "mb-reports-" + Guid.NewGuid().ToString("N"));
    private readonly Localizer _en = new() { Language = "en" };
    private readonly Localizer _es = new() { Language = "es" };
    private DateTime _clock = Now;

    private BurnReportStore Store => new(_folder, () => _clock);

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private static readonly BurnReportInfo Info = new()
    {
        AppVersion = "1.2.3",
        ProjectPath = @"C:\music\noches.mbproj",
        AlbumTitle = "Noches de ruta",
        AlbumPerformer = "Los Faros",
        DriveName = "F: GU90N",
        SpeedX = 16,
        Copies = 2,
        Verify = true,
        VerifyMode = VerifyMode.Quick,
        CdTextLanguage = 0x0A,
        AsciiOnly = true,
    };

    private static VerifyReport Report(bool ok, CdTextCheck? cdText = null) =>
        new(true, cdText is null ? CdTextVerify.Ok : CdTextVerify.Mismatch,
            [new TrackVerify(1, ok, ok ? 0 : 4, 0, 0x12345678)], 6)
        {
            CdTextDetail = cdText,
        };

    private static BurnOutcome Outcome(BurnResult result, string? code, params CopyResult[] copies) =>
        new(result, code)
        {
            Copies = copies,
            Reports = copies.Select(c => c.Report).OfType<VerifyReport>().ToList(),
            Warnings = copies.Select(c => c.VerifyWarning).OfType<string>().ToList(),
            CopiesDone = copies.Count(c => c.Written),
        };

    [Fact]
    public void Success_WritesOkFile()
    {
        var path = Store.Write(Outcome(BurnResult.Success, null, new CopyResult(1, 2, true, Report(true)),
                                       new CopyResult(2, 2, true, Report(true))), Info, _en);

        Path.GetFileName(path).Should().Be("burn-20261205-140322.txt");
        File.ReadLines(path!).First().Should().Be("Status: OK");
    }

    [Fact]
    public void VerifyError_WritesFailFile()
    {
        var o = Outcome(BurnResult.Success, null, new CopyResult(1, 2, true, Report(true)), new CopyResult(2, 2, true, Report(false)));

        var path = Store.Write(o, Info, _en);

        Path.GetFileName(path).Should().Be("burn-20261205-140322-FAIL.txt");
        File.ReadLines(path!).First().Should().Be("Status: FAIL");
    }

    [Fact]
    public void VerifyWarningWithoutReport_IsAFailure()
    {
        BurnReportStore.HasFailure(Outcome(BurnResult.Success, null, new CopyResult(1, 1, true, VerifyWarning: "VerifyNoToc")))
                       .Should().BeTrue();
        BurnReportStore.HasFailure(new BurnOutcome(BurnResult.Success) { Warnings = ["VerifyFailed:read error"] }).Should().BeTrue();
        BurnReportStore.HasFailure(new BurnOutcome(BurnResult.Success) { Warnings = ["UnlockFailed"] }).Should().BeFalse();
    }

    [Fact]
    public void FailedResult_WritesFailFile()
    {
        var path = Store.Write(Outcome(BurnResult.Failed, "DriveError", new CopyResult(1, 1, false)) with { Detail = "sense 3/0C/00" },
                               Info, _en);

        Path.GetFileName(path).Should().Be("burn-20261205-140322-FAIL.txt");
        var text = File.ReadAllText(path!);
        text.Should().StartWith("Status: FAIL").And.Contain("Result: Failed").And.Contain("Code: DriveError")
            .And.Contain("Detail: sense 3/0C/00").And.Contain("Copy 1/1: not completed");
    }

    [Fact]
    public void FailureBeforeTheFirstCopy_IsStillWritten()
    {
        Store.Write(new BurnOutcome(BurnResult.Failed, "ImageFailed", "disk full"), Info, _en).Should().NotBeNull();
    }

    [Fact]
    public void CancelledWithoutErrors_IsOk()
    {
        var o = Outcome(BurnResult.Cancelled, null, new CopyResult(1, 2, true, Report(true)), new CopyResult(2, 2, false));

        BurnReportStore.HasFailure(o).Should().BeFalse();
        Path.GetFileName(Store.Write(o, Info, _en)).Should().Be("burn-20261205-140322.txt");
    }

    [Fact]
    public void StoppedAfterVerifyError_IsAFailure()
    {
        var o = Outcome(BurnResult.Cancelled, "StoppedAfterVerifyError", new CopyResult(1, 2, true, Report(false))) with { Detail = "1" };

        Path.GetFileName(Store.Write(o, Info, _en)).Should().EndWith("-FAIL.txt");
    }

    [Theory]
    [InlineData(BurnResult.Blocked, "NoDisc")]
    [InlineData(BurnResult.Blocked, "MissingFiles")]
    [InlineData(BurnResult.Cancelled, "EraseDeclined")]
    [InlineData(BurnResult.Cancelled, null)]
    public void BlockedOrDeclinedBeforeAnyCopy_WritesNothing(BurnResult result, string? code)
    {
        Store.Write(new BurnOutcome(result, code), Info, _en).Should().BeNull();
        Directory.Exists(_folder).Should().BeFalse();
    }

    [Fact]
    public void SameSecond_DoesNotOverwrite()
    {
        var o = Outcome(BurnResult.Success, null, new CopyResult(1, 1, true, Report(true)));
        var first = Store.Write(o, Info, _en);
        var second = Store.Write(o, Info, _en);

        Path.GetFileName(second).Should().Be("burn-20261205-140322-2.txt");
        File.Exists(first).Should().BeTrue();
    }

    [Fact]
    public void UnwritableFolder_ReturnsNullWithoutThrowing()
    {
        // A file where the folder should be: the directory cannot be created.
        File.WriteAllText(_folder, "x");
        try
        {
            Store.Write(new BurnOutcome(BurnResult.Failed, "DriveError"), Info, _en).Should().BeNull();
        }
        finally
        {
            File.Delete(_folder);
        }
    }

    [Fact]
    public void Text_English_HasHeaderSettingsCopiesAndCdTextDetail()
    {
        var detail = new CdTextCheck(3, 120, 118, 2, []);
        var o = Outcome(BurnResult.Success, null, new CopyResult(1, 2, true, Report(true)),
                        new CopyResult(2, 2, true, Report(true, detail))) with { Warnings = ["UnlockFailed"] };

        var text = BurnReportStore.BuildText(o, Info, Now, _en);

        text.Should().StartWith("Status: FAIL" + Environment.NewLine + "MusicBurner burn report");
        text.Should().Contain("Date: 2026-12-05 14:03:22").And.Contain("App version: 1.2.3")
            .And.Contain(@"Project: C:\music\noches.mbproj").And.Contain("Album: Noches de ruta — Los Faros")
            .And.Contain("Drive: F: GU90N");
        text.Should().Contain("Speed: 16x").And.Contain("Copies: 2").And.Contain("Simulation (test write): No")
            .And.Contain("Verification: Quick (sampling)").And.Contain("CD-Text language: Spanish (0x0A)")
            .And.Contain("CD-Text ASCII only: Yes").And.Contain("CD-Text car player compatibility: No");
        text.Should().Contain("Result: Success").And.Contain("UnlockFailed");
        text.Should().Contain("Copy 1/2: written").And.Contain("Copy 2/2: written");
        text.Should().Contain("CD-Text: 3 reads, 2 of 120 packs with a bad CRC");
        text.IndexOf("Copy 2/2", StringComparison.Ordinal).Should()
            .BeLessThan(text.IndexOf("CD-Text: 3 reads", StringComparison.Ordinal), "the detail belongs to copy 2");
    }

    [Fact]
    public void Text_Spanish_IsLocalized()
    {
        var detail = new CdTextCheck(3, 120, 120, 0, ["Title/0"]);
        var o = Outcome(BurnResult.Cancelled, null, new CopyResult(1, 2, true, Report(true, detail)), new CopyResult(2, 2, false));

        var text = BurnReportStore.BuildText(o, Info with { ProjectPath = null }, Now, _es);

        text.Should().StartWith("Status: FAIL" + Environment.NewLine + "Informe de grabación de MusicBurner");
        text.Should().Contain("Fecha: 2026-12-05 14:03:22").And.Contain("Proyecto: (sin guardar)")
            .And.Contain("Velocidad: 16x").And.Contain("Idioma del CD-Text: Español (0x0A)")
            .And.Contain("Resultado: Cancelado").And.Contain("Copia 1/2: grabada").And.Contain("Copia 2/2: no completada")
            .And.Contain("CD-Text: 3 lecturas, 0 de 120 paquetes con CRC inválido; campos: Title/0");
    }

    [Fact]
    public void Cleanup_DeletesOldOk_KeepsOldFail_RecentOk_AndOtherFiles()
    {
        Directory.CreateDirectory(_folder);
        var old = Now.AddDays(-31);
        string Make(string name, string firstLine, DateTime written)
        {
            var p = Path.Combine(_folder, name);
            File.WriteAllText(p, firstLine + Environment.NewLine + "x", new System.Text.UTF8Encoding(true));
            File.SetLastWriteTime(p, written);
            return p;
        }

        var oldOk = Make("burn-20261101-100000.txt", "Status: OK", old);
        var oldFail = Make("burn-20261101-110000-FAIL.txt", "Status: FAIL", old);
        var oldFailStatusOnly = Make("burn-20261101-120000.txt", "Status: FAIL", old);
        var oldNoStatus = Make("burn-20261101-130000.txt", "something else", old);
        var recentOk = Make("burn-20261201-100000.txt", "Status: OK", Now.AddDays(-29));
        var other = Make("notes.txt", "Status: OK", old);
        var otherExt = Make("burn-20261101-100000.log", "Status: OK", old);

        Store.Cleanup().Should().Be(1);

        File.Exists(oldOk).Should().BeFalse();
        File.Exists(oldFail).Should().BeTrue();
        File.Exists(oldFailStatusOnly).Should().BeTrue();
        File.Exists(oldNoStatus).Should().BeTrue("only reports known to be OK are deleted");
        File.Exists(recentOk).Should().BeTrue();
        File.Exists(other).Should().BeTrue();
        File.Exists(otherExt).Should().BeTrue();
    }

    [Fact]
    public void Cleanup_WrittenReports_RoundTrip()
    {
        var ok = Store.Write(Outcome(BurnResult.Success, null, new CopyResult(1, 1, true, Report(true))), Info, _en)!;
        _clock = Now.AddSeconds(1);
        var fail = Store.Write(Outcome(BurnResult.Success, null, new CopyResult(1, 1, true, Report(false))), Info, _es)!;
        File.SetLastWriteTime(ok, Now.AddDays(-40));
        File.SetLastWriteTime(fail, Now.AddDays(-40));

        _clock = Now;
        Store.Cleanup().Should().Be(1);
        File.Exists(ok).Should().BeFalse();
        File.Exists(fail).Should().BeTrue();
    }

    [Fact]
    public void Cleanup_MissingFolder_DoesNothing() => Store.Cleanup().Should().Be(0);
}
