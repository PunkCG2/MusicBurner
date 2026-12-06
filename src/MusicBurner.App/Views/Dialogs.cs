using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using MusicBurner.App.Localization;
using MusicBurner.App.Services;
using MusicBurner.Optical;

namespace MusicBurner.App.Views;

/// <summary>Small modal dialogs of the track table (value prompt, import report, file picker).</summary>
internal static class Dialogs
{
    /// <summary>Asks for a text value. Returns null when cancelled; "" is a valid answer.</summary>
    public static async Task<string?> PromptAsync(Window owner, string title, string label, string initial)
    {
        var loc = Localizer.Instance;
        var box = new TextBox { Text = initial, MinWidth = 320 };
        string? result = null;
        var dialog = CreateWindow(title);
        var ok = new Button { Content = loc["PromptOk"], IsDefault = true, Classes = { "hifi" } };
        var cancel = new Button { Content = loc["PromptCancel"], IsCancel = true, Classes = { "hifi" } };
        ok.Click += (_, _) =>
        {
            result = box.Text ?? "";
            dialog.Close();
        };
        cancel.Click += (_, _) => dialog.Close();
        dialog.Content = Layout(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap }, box, ok, cancel);
        dialog.Opened += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
        await dialog.ShowDialog(owner);
        return result;
    }

    /// <summary>Lists the files an import rejected, with the reason.</summary>
    public static async Task ShowRejectedAsync(Window owner, ImportResult result)
    {
        if (result.Rejected.Count == 0) return;
        var loc = Localizer.Instance;
        var lines = string.Join(Environment.NewLine, result.Rejected.Select(r => $"{Path.GetFileName(r.Path)} — {r.Reason}"));
        var list = new TextBox
        {
            Text = lines,
            IsReadOnly = true,
            TextWrapping = TextWrapping.NoWrap,
            MaxHeight = 260,
            MinWidth = 420,
        };
        var dialog = CreateWindow(loc["ImportRejectedTitle"]);
        var ok = new Button { Content = loc["PromptOk"], IsDefault = true, IsCancel = true, Classes = { "hifi" } };
        ok.Click += (_, _) => dialog.Close();
        dialog.Content = Layout(new TextBlock { Text = loc["ImportRejectedIntro"] }, list, ok, null);
        await dialog.ShowDialog(owner);
    }

    /// <summary>Opens the "+ Add" file picker; returns local paths (empty when cancelled).</summary>
    public static async Task<IReadOnlyList<string>> PickAudioFilesAsync(TopLevel owner)
    {
        var loc = Localizer.Instance;
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = loc["ImportPickTitle"],
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType(loc["ImportFilterAudio"])
                {
                    Patterns = ImportService.AudioExtensions.Select(e => "*" + e).Order().ToArray(),
                },
            ],
        });
        return files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
    }

    /// <summary>Picks one audio file ("Locate…"); null when cancelled.</summary>
    public static async Task<string?> PickAudioFileAsync(TopLevel owner, string title)
    {
        var loc = Localizer.Instance;
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(loc["ImportFilterAudio"])
                {
                    Patterns = ImportService.AudioExtensions.Select(e => "*" + e).Order().ToArray(),
                },
            ],
        });
        return files.Select(f => f.TryGetLocalPath()).OfType<string>().FirstOrDefault();
    }

    /// <summary>Picks one cover image (JPEG/PNG); null when cancelled.</summary>
    public static async Task<string?> PickImageFileAsync(TopLevel owner, string title)
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(Localizer.Instance["CoverFilter"])
                {
                    Patterns = CoverImage.Extensions.Select(e => "*" + e).ToArray(),
                    MimeTypes = ["image/jpeg", "image/png"],
                },
            ],
        });
        return files.Select(f => f.TryGetLocalPath()).OfType<string>().FirstOrDefault();
    }

    /// <summary><see cref="IImagePicker"/> over the platform file picker of <paramref name="owner"/>.</summary>
    public static IImagePicker ImagePicker(TopLevel owner) => new TopLevelImagePicker(owner);

    /// <summary>
    /// Tells the user about a chosen cover image: why it was not set, or a warning (large, not JPEG/PNG). Nothing when
    /// cancelled or fine.
    /// </summary>
    public static Task ShowCoverResultAsync(Window owner, CoverPickResult r) =>
        (r.Error ?? r.Warning) is { } text
            ? ShowMessageAsync(owner, Localizer.Instance["CoverWarningTitle"], text, critical: r.Error is not null)
            : Task.CompletedTask;

    private sealed class TopLevelImagePicker(TopLevel owner) : IImagePicker
    {
        public Task<string?> PickImageAsync(string title) => PickImageFileAsync(owner, title);
    }

    private static FilePickerFileType ProjectType => new(Localizer.Instance["ProjectFilter"]) { Patterns = ["*" + ProjectSession.Extension] };

    /// <summary>Picks a project file to open; null when cancelled.</summary>
    public static async Task<string?> PickProjectToOpenAsync(TopLevel owner)
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Localizer.Instance["ProjectOpenTitle"],
            AllowMultiple = false,
            FileTypeFilter = [ProjectType],
        });
        return files.Select(f => f.TryGetLocalPath()).OfType<string>().FirstOrDefault();
    }

    /// <summary>Asks where to save the project; null when cancelled.</summary>
    public static async Task<string?> PickProjectToSaveAsync(TopLevel owner, string suggestedName)
    {
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Localizer.Instance["ProjectSaveTitle"],
            SuggestedFileName = suggestedName + ProjectSession.Extension,
            DefaultExtension = ProjectSession.Extension.TrimStart('.'),
            FileTypeChoices = [ProjectType],
            ShowOverwritePrompt = true,
        });
        return file?.TryGetLocalPath();
    }

    /// <summary>Yes/No question; true for yes.</summary>
    public static async Task<bool> ConfirmAsync(Window owner, string title, string text)
    {
        var loc = Localizer.Instance;
        var answer = false;
        var dialog = CreateWindow(title);
        var yes = new Button { Content = loc["DialogYes"], Classes = { "hifi" } };
        var no = new Button { Content = loc["DialogNo"], IsDefault = true, IsCancel = true, Classes = { "hifi" } };
        yes.Click += (_, _) =>
        {
            answer = true;
            dialog.Close();
        };
        no.Click += (_, _) => dialog.Close();
        dialog.Content = Layout(Text(text), new Panel(), yes, no);
        await dialog.ShowDialog(owner);
        return answer;
    }

    /// <summary>"Save the changes?": true = save, false = discard, null = cancel.</summary>
    public static async Task<bool?> AskSaveChangesAsync(Window owner, string projectName)
    {
        var loc = Localizer.Instance;
        bool? answer = null;
        var dialog = CreateWindow(loc["ProjectDirtyTitle"]);
        var save = new Button { Content = loc["DialogSave"], IsDefault = true, Classes = { "hifi" } };
        var discard = new Button { Content = loc["DialogDontSave"], Classes = { "hifi" } };
        var cancel = new Button { Content = loc["PromptCancel"], IsCancel = true, Classes = { "hifi" } };
        save.Click += (_, _) =>
        {
            answer = true;
            dialog.Close();
        };
        discard.Click += (_, _) =>
        {
            answer = false;
            dialog.Close();
        };
        cancel.Click += (_, _) => dialog.Close();
        var panel = (StackPanel)Layout(Text(loc.Format("ProjectDirtyText", projectName)), new Panel(), save, discard);
        ((StackPanel)panel.Children[^1]).Children.Add(cancel);
        dialog.Content = panel;
        await dialog.ShowDialog(owner);
        return answer;
    }

    /// <summary>Message with an OK button; <paramref name="details"/> (optional) is shown in a read-only box.</summary>
    public static async Task ShowMessageAsync(Window owner, string title, string text, string? details = null, bool critical = false)
    {
        var loc = Localizer.Instance;
        var dialog = CreateWindow(title);
        var ok = new Button { Content = loc["PromptOk"], IsDefault = true, IsCancel = true, Classes = { "hifi" } };
        ok.Click += (_, _) => dialog.Close();
        Control middle = details is null ? new Panel() : ReportBox(details);
        var message = Text(text);
        if (critical)
        {
            // Critical: bold, in the warning color.
            message.FontWeight = FontWeight.Bold;
            message.Bind(TextBlock.ForegroundProperty, message.GetResourceObservable("WarningBrush"));
        }

        dialog.Content = Layout(message, middle, ok, null);
        await dialog.ShowDialog(owner);
    }

    /// <summary>Result of REC: message, warnings and the per-track verification report (spec §9.5).</summary>
    public static Task ShowBurnOutcomeAsync(Window owner, BurnOutcome o, int copiesRequested)
    {
        var loc = Localizer.Instance;
        // A user cancel without any copy done needs no dialog: the LCD already went back.
        if (o.Result == BurnResult.Cancelled && o.Code is null && o.CopiesDone == 0) return Task.CompletedTask;
        var text = BurnMessages.OutcomeText(o, copiesRequested, loc);
        // The drive burned for real during a simulation: its own title, so it cannot be mistaken for a routine error.
        var title = o.BurnedDespiteSimulation ? loc["BurnRealDespiteSimulationTitle"] : loc["BurnResultTitle"];
        // A failed verification is as important as a failed burn: shown in the warning style too.
        var critical = o.BurnedDespiteSimulation || (o.Result == BurnResult.Success && !o.VerifyOk)
                       || o.Code == "StoppedAfterVerifyError";
        return ShowMessageAsync(owner, title, text, o.Reports.Count == 0 ? null : VerifyReportText(o), critical);
    }

    /// <summary>
    /// Copy <paramref name="copy"/> of <paramref name="copies"/> failed its verification: shows its report (or the
    /// reason the verification could not finish) right away. True = continue with the next copy (default button),
    /// false = stop (also Escape or closing the dialog).
    /// </summary>
    public static async Task<bool> ContinueAfterVerifyErrorAsync(Window owner, VerifyReport? report, string? warning,
                                                                 int copy, int copies)
    {
        var loc = Localizer.Instance;
        var answer = false;
        var dialog = CreateWindow(loc["VerifyErrorPromptTitle"]);
        var next = new Button { Content = loc.Format("VerifyErrorPromptContinue", copy + 1), IsDefault = true, Classes = { "hifi" } };
        var stop = new Button { Content = loc["VerifyErrorPromptStop"], IsCancel = true, Classes = { "hifi" } };
        next.Click += (_, _) =>
        {
            answer = true;
            dialog.Close();
        };
        stop.Click += (_, _) => dialog.Close();

        var text = loc.Format("VerifyErrorPromptText", copy, copies);
        if (warning is not null) text += Environment.NewLine + BurnMessages.WarningText(warning, loc);
        // Same warning style as a failed burn: bold, in the warning color.
        var message = Text(text);
        message.FontWeight = FontWeight.Bold;
        message.Bind(TextBlock.ForegroundProperty, message.GetResourceObservable("WarningBrush"));
        Control middle = report is null ? new Panel() : ReportBox(VerifyReportText(report));
        dialog.Content = Layout(message, middle, next, stop);
        await dialog.ShowDialog(owner);
        return answer;
    }

    /// <summary>Every verification report of <paramref name="o"/>, headed by its copy number when there are several.</summary>
    public static string VerifyReportText(BurnOutcome o)
    {
        ArgumentNullException.ThrowIfNull(o);
        var loc = Localizer.Instance;
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < o.Reports.Count; i++)
        {
            if (o.Reports.Count > 1) sb.AppendLine(loc.Format("VerifyReportCopy", i + 1));
            sb.AppendLine(VerifyReportText(o.Reports[i]));
            sb.AppendLine();
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// One report: TOC, CD-Text (with the read-back detail on a mismatch), read offset, quick-verification coverage,
    /// then per track: OK, differing sectors, C2 errors, CRC32.
    /// </summary>
    public static string VerifyReportText(VerifyReport r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var loc = Localizer.Instance;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(loc.Format("VerifyReportToc", r.TocOk ? loc["VerifyOkWord"] : loc["VerifyFailWord"]));
        sb.AppendLine(loc.Format("VerifyReportCdText", loc["VerifyCdText_" + r.CdText]));
        if (r.CdText == CdTextVerify.Mismatch && r.CdTextDetail is { } d)
        {
            var line = loc.Format("VerifyReportCdTextDetail", d.Reads, d.BadCrcPacks, d.ExpectedPacks);
            if (d.Differences.Count > 0) line += loc.Format("VerifyReportCdTextFields", string.Join(", ", d.Differences));
            sb.AppendLine(line);
            // Different fields point to the data written; bad CRCs alone point to the read (disc or drive).
            if (d.Differences.Count > 0) sb.AppendLine(loc["VerifyCdTextHintData"]);
            else if (d.BadCrcPacks > 0) sb.AppendLine(loc["VerifyCdTextHintRead"]);
        }

        sb.AppendLine(loc.Format("VerifyReportOffset", r.ReadOffsetSamples));
        if (r.Sampled) sb.AppendLine(BurnMessages.QuickCoverageText(r.Coverage, loc));
        sb.AppendLine(loc["VerifyReportColumns"]);
        foreach (var t in r.Tracks)
        {
            sb.AppendLine(string.Create(inv,
                $"{t.Number,2}  {(t.Ok ? loc["VerifyOkWord"] : loc["VerifyFailWord"]),-6}  {t.DifferingSectors,8}  {t.C2Errors,6}  {t.Crc32:X8}"));
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>Read-only monospace box for a report.</summary>
    private static TextBox ReportBox(string text) => new()
    {
        Text = text,
        IsReadOnly = true,
        TextWrapping = TextWrapping.NoWrap,
        FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"),
        MaxHeight = 320,
        MinWidth = 460,
    };

    private static TextBlock Text(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 };

    /// <summary>Local paths of dropped files and folders.</summary>
    public static IReadOnlyList<string> LocalPaths(IEnumerable<IStorageItem>? items) =>
        (items ?? []).Select(i => i.TryGetLocalPath()).OfType<string>().ToList();

    private static Window CreateWindow(string title)
    {
        var w = new Window
        {
            Title = title,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        w.Bind(Window.BackgroundProperty, w.GetResourceObservable("DialogBrush"));
        w.Bind(Window.ForegroundProperty, w.GetResourceObservable("DialogForegroundBrush"));
        return w;
    }

    private static Control Layout(Control top, Control middle, Button ok, Button? cancel)
    {
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
        };
        buttons.Children.Add(ok);
        if (cancel is not null) buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(16), Spacing = 10 };
        panel.Children.Add(top);
        panel.Children.Add(middle);
        panel.Children.Add(buttons);
        return panel;
    }
}
