using Microsoft.Extensions.DependencyInjection;
using MusicBurner.App.Fakes;
using MusicBurner.App.Platform;
using MusicBurner.App.Services;
using MusicBurner.App.Settings;
using MusicBurner.App.ViewModels;
using MusicBurner.Core.CdText;
using MusicBurner.Core.Model;
using MusicBurner.Optical;
using MusicBurner.Optical.Burn;
using MusicBurner.Optical.Mmc;
using MusicBurner.Optical.Verify;

namespace MusicBurner.App;

/// <summary>
/// Dependency injection root. <c>--demo</c> registers the simulated drive stack from <c>Fakes/</c>;
/// otherwise the platform implementations (chosen with <see cref="OperatingSystem.IsWindows"/>) are used.
/// </summary>
public static class Composition
{
    /// <summary>Builds the service provider.</summary>
    /// <param name="demo">Use the simulated drive, medium, burner and verifier, and the demo project.</param>
    /// <param name="store">Settings store; defaults to the portable store next to the executable.</param>
    public static ServiceProvider Build(bool demo, SettingsStore? store = null)
    {
        var services = new ServiceCollection();
        store ??= new SettingsStore();
        services.AddSingleton(store);
        services.AddSingleton(sp => sp.GetRequiredService<SettingsStore>().Load());

        if (demo) RegisterDemo(services);
        else RegisterPlatform(services);

        // Persisted per-drive simulation flags (written on the UI thread by the coordinator).
        services.AddSingleton(sp => new DriveFlags(sp.GetRequiredService<AppSettings>(),
            () => sp.GetRequiredService<SettingsStore>().Save(sp.GetRequiredService<AppSettings>())));
        services.AddSingleton(sp => new DriveMonitor(sp.GetRequiredService<DriveMediaSource>(), sp.GetRequiredService<AppSettings>()));
        services.AddSingleton(sp => new BurnCoordinator(
            sp.GetRequiredService<DriveMediaSource>(), sp.GetRequiredService<IDiscBurner>(),
            sp.GetRequiredService<IDiscEraser>(), sp.GetRequiredService<IDiscVerifier>(),
            sp.GetRequiredService<IPcmImageFactory>(), sp.GetRequiredService<IDiscHandling>(),
            sp.GetRequiredService<DriveFlags>(), sp.GetRequiredService<DriveMonitor>())
        {
            // The demo project's files are fictitious.
            FileExists = demo ? _ => true : File.Exists,
        });
        services.AddSingleton(_ => new TagSaveService());
        // Burn reports of real runs only: the demo burns nothing.
        if (!demo) services.AddSingleton(_ => new BurnReportStore(AppDataPaths.Reports, () => DateTime.Now));

        // The LCD figures come from the track table's project.
        services.AddSingleton(ProjectSummary.Empty);
        services.AddSingleton(sp => new ImportService(sp.GetRequiredService<IAudioProbe>()));
        services.AddSingleton<TrackListViewModel>();
        services.AddSingleton(sp => new ProjectSession(sp.GetRequiredService<TrackListViewModel>(),
            sp.GetRequiredService<AppSettings>(), sp.GetRequiredService<ImportService>()));
        services.AddSingleton<LcdViewModel>();
        services.AddSingleton<ActionBarViewModel>();
        services.AddSingleton<MainWindowViewModel>();
        return services.BuildServiceProvider();
    }

    private static void RegisterDemo(IServiceCollection services)
    {
        services.AddSingleton<IDriveWatcher, FakeDriveWatcher>(_ => new FakeDriveWatcher());
        services.AddSingleton<IMediaInfoProvider, FakeMediaInfo>();
        services.AddSingleton(sp => new DriveMediaSource(sp.GetRequiredService<IDriveWatcher>(), sp.GetRequiredService<IMediaInfoProvider>())
        {
            Flags = sp.GetRequiredService<DriveFlags>(),
        });
        services.AddSingleton<IDiscBurner, FakeBurner>();
        services.AddSingleton<IDiscEraser, FakeEraser>();
        services.AddSingleton<IDiscVerifier, FakeVerifier>();
        services.AddSingleton<IPcmImageFactory, FakeImageFactory>();
        // The demo eject makes the demo medium absent for one query, as a real tray does (a simulation is only judged
        // after the disc was seen absent).
        services.AddSingleton<IDiscHandling>(sp => new FakeDiscHandling
        {
            OnEject = () =>
            {
                if (sp.GetRequiredService<IMediaInfoProvider>() is FakeMediaInfo m) m.Ejected = true;
            },
        });
        services.AddSingleton<IDriveCommands, FakeDriveCommands>();
        services.AddSingleton<IAudioProbe, AudioProbeAdapter>();
        services.AddSingleton(_ => DemoProject.Create());
    }

    private static void RegisterPlatform(IServiceCollection services)
    {
        services.AddSingleton(_ => CreateWatcher());
        // One MediaInfoProvider per drive: its CD-Text probe cache is keyed by the medium only.
        services.AddSingleton(sp => new DriveMediaSource(sp.GetRequiredService<IDriveWatcher>(), _ => new MediaInfoProvider())
        {
            Flags = sp.GetRequiredService<DriveFlags>(),
        });
        services.AddSingleton<IDiscBurner>(_ => new SaoBurner(CdTextEncoder.ToLeadInSectors));
        services.AddSingleton<IDiscEraser, QuickEraser>();
        // Verify speed diagnostics go to the --diag log (Trace has no listener otherwise).
        services.AddSingleton<IDiscVerifier>(_ => new DiscVerifier { Diagnostics = line => System.Diagnostics.Trace.TraceInformation(line) });
        services.AddSingleton<IPcmImageFactory>(sp =>
        {
            var images = new PcmImageFactory();
            // Leftover images of earlier runs are deleted in the background, not on the UI thread.
            _ = Task.Run(images.DeleteStale).ContinueWith(
                t => System.Diagnostics.Trace.TraceWarning($"Deleting stale images failed: {t.Exception?.GetBaseException().Message}"),
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            return images;
        });
        services.AddSingleton<IDiscHandling, MmcDiscHandling>();
        services.AddSingleton<IDriveCommands>(sp => new MmcDriveCommands(
            sp.GetRequiredService<DriveMediaSource>(), sp.GetRequiredService<AppSettings>(), sp.GetRequiredService<IDiscHandling>()));
        services.AddSingleton<IAudioProbe, AudioProbeAdapter>();
        services.AddSingleton(_ => new BurnProject { DitherSeed = Random.Shared.Next() });
    }

    private static IDriveWatcher CreateWatcher()
    {
        if (!OperatingSystem.IsWindows()) return new NoDriveWatcher();

        // Starts empty and swaps the IMAPI2 watcher in when it is ready: creating it can take seconds (or hang on a
        // busy drive), and on the STA UI thread it never returns. IMAPI2 unavailable leaves the list empty.
        return new DeferredDriveWatcher(() => new MusicBurner.Platform.Windows.ImapiDriveWatcher());
    }
}
