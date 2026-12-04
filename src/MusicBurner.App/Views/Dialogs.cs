using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using MusicBurner.App.Localization;
using MusicBurner.App.Services;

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
