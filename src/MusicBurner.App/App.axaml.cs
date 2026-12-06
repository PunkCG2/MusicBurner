using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Microsoft.Extensions.DependencyInjection;
using MusicBurner.App.Localization;
using MusicBurner.App.Services;
using MusicBurner.App.Settings;
using MusicBurner.App.Themes;
using MusicBurner.App.ViewModels;

namespace MusicBurner.App;

public partial class App : Application
{
    private ServiceProvider? _services;

    /// <summary>Run against the simulated drive stack (<c>--demo</c>).</summary>
    public bool DemoMode { get; init; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        _services = Composition.Build(DemoMode);
        var settings = _services.GetRequiredService<AppSettings>();
        Localizer.Instance.Language = settings.UiLanguage;
        ThemeManager.Apply(this, settings);

        // Old reports without failures are deleted in the background (best effort); failed ones are kept.
        if (_services.GetService<BurnReportStore>() is { } reports)
        {
            _ = Task.Run(reports.Cleanup);
        }

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow { DataContext = _services.GetRequiredService<MainWindowViewModel>() };
            // Medium polling every 2 s (suspended while REC holds the drive).
            _services.GetRequiredService<DriveMonitor>().Start();
            desktop.Exit += (_, _) => _services.Dispose();
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Re-applies theme, colors and language after the options changed.</summary>
    public void ApplyAppearance(AppSettings settings)
    {
        Localizer.Instance.Language = settings.UiLanguage;
        ThemeManager.Apply(this, settings);
    }
}
