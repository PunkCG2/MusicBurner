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

        services.AddSingleton<SessionDriveFlags>();
        services.AddSingleton(sp => new DriveMonitor(sp.GetRequiredService<DriveMediaSource>(), sp.GetRequiredService<AppSettings>()));
        services.AddSingleton(sp => new BurnCoordinator(
            sp.GetRequiredService<DriveMediaSource>(), sp.GetRequiredService<IDiscBurner>(),
            sp.GetRequiredService<IDiscEraser>(), sp.GetRequiredService<IDiscVerifier>(),
            sp.GetRequiredService<IPcmImageFactory>(), sp.GetRequiredService<IDiscHandling>(),
            sp.GetRequiredService<SessionDriveFlags>(), sp.GetRequiredService<DriveMonitor>())
        {
            // The demo project's files are fictitious.
            FileExists = demo ? _ => true : File.Exists,
        });
        services.AddSingleton(_ => new TagSaveService());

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
        services.AddSingleton(sp => new DriveMediaSource(sp.GetRequiredService<IDriveWatcher>(), sp.GetRequiredService<IMediaInfoProvider>()));
        services.AddSingleton<IDiscBurner, FakeBurner>();
        services.AddSingleton<IDiscEraser, FakeEraser>();
        services.AddSingleton<IDiscVerifier, FakeVerifier>();
        services.AddSingleton<IPcmImageFactory, FakeImageFactory>();
        services.AddSingleton<IDiscHandling, FakeDiscHandling>();
        services.AddSingleton<IDriveCommands, FakeDriveCommands>();
        services.AddSingleton<IAudioProbe, AudioProbeAdapter>();
        services.AddSingleton(_ => DemoProject.Create());
    }

    private static void RegisterPlatform(IServiceCollection services)
    {
        services.AddSingleton(_ => CreateWatcher());
        // One MediaInfoProvider per drive: its CD-Text probe cache is keyed by the medium only.
        services.AddSingleton(sp => new DriveMediaSource(sp.GetRequiredService<IDriveWatcher>(), _ => new MediaInfoProvider()));
        services.AddSingleton<IDiscBurner>(_ => new SaoBurner(CdTextEncoder.ToLeadInSectors));
        services.AddSingleton<IDiscEraser, QuickEraser>();
        services.AddSingleton<IDiscVerifier, DiscVerifier>();
        services.AddSingleton<IPcmImageFactory>(_ =>
        {
            var images = new PcmImageFactory();
            images.DeleteStale();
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
        try
        {
            // Created from an MTA pool thread: constructing it on the STA UI thread deadlocks (observed: the
            // constructor never returns when called from Avalonia's STA main thread).
            var created = Task.Run(() => new MusicBurner.Platform.Windows.ImapiDriveWatcher());
            if (!created.Wait(TimeSpan.FromSeconds(30)))
            {
                System.Diagnostics.Trace.TraceError("IMAPI2 drive watcher did not start within 30 s.");
                return new NoDriveWatcher();
            }

            return created.Result;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // IMAPI2 unavailable (service disabled, stripped Windows): the app still edits projects.
            System.Diagnostics.Trace.TraceError($"IMAPI2 drive watcher unavailable: {ex.Message}");
            return new NoDriveWatcher();
        }
    }
}
