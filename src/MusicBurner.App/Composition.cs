using Microsoft.Extensions.DependencyInjection;
using MusicBurner.App.Fakes;
using MusicBurner.App.Platform;
using MusicBurner.App.Services;
using MusicBurner.App.Settings;
using MusicBurner.App.ViewModels;
using MusicBurner.Core.Model;
using MusicBurner.Optical;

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

        // The LCD figures come from the track table's project.
        services.AddSingleton(ProjectSummary.Empty);
        // Interim probe until MusicBurner.Audio's AudioProbe (Task 9) is wired through an IAudioProbe adapter.
        services.AddSingleton<IAudioProbe, InterimAudioProbe>();
        services.AddSingleton(sp => new ImportService(sp.GetRequiredService<IAudioProbe>()));
        services.AddSingleton<TrackListViewModel>();
        services.AddSingleton<LcdViewModel>();
        services.AddSingleton<ActionBarViewModel>();
        services.AddSingleton<MainWindowViewModel>();
        return services.BuildServiceProvider();
    }

    private static void RegisterDemo(IServiceCollection services)
    {
        services.AddSingleton<IDriveWatcher, FakeDriveWatcher>(_ => new FakeDriveWatcher());
        services.AddSingleton<IMediaInfoProvider, FakeMediaInfo>();
        services.AddSingleton<IDiscBurner, FakeBurner>();
        services.AddSingleton<IDiscVerifier, FakeVerifier>();
        services.AddSingleton<IDriveCommands, FakeDriveCommands>();
        services.AddSingleton(_ => DemoProject.Create());
    }

    private static void RegisterPlatform(IServiceCollection services)
    {
        // The MMC engine (Optical) and the Windows transport/watcher are delivered by other streams;
        // until they are wired here the app starts with no drive (LCD "NO DISC") and without IDriveCommands
        // (eject disabled).
        services.AddSingleton<IDriveWatcher, NoDriveWatcher>();
        services.AddSingleton(_ => new BurnProject());
    }
}
