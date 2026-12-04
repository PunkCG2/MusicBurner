using FFmpeg.AutoGen;
using System.Runtime.InteropServices;

namespace MusicBurner.Audio.Native;

/// <summary>
/// Locates and binds the minimal FFmpeg build shipped with the app (native/ffmpeg).
/// </summary>
/// <remarks>
/// Loading strategy: option (b) of spec §5. The four FFmpeg DLLs keep their upstream
/// names (avutil-61.dll, avcodec-63.dll, ...) and <see cref="ffmpeg.RootPath"/> is
/// pointed at the first directory that contains them, searched in this order:
/// <list type="number">
///   <item><c>AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES")</c>: in a single-file
///   self-extracting publish this includes the extraction folder of the bundled native
///   libraries; in a normal build it includes the app folder.</item>
///   <item><see cref="AppContext.BaseDirectory"/> (dotnet test, framework-dependent runs).</item>
/// </list>
/// FFmpeg.AutoGen loads each library by full path, dependencies first, so the DLLs
/// resolve each other without touching the process DLL search path.
/// </remarks>
public static class FfmpegLoader
{
    /// <summary>Libraries of the minimal build (spec §5), loaded eagerly to fail fast.</summary>
    private static readonly string[] RequiredLibraries = ["avutil", "swresample", "avcodec", "avformat"];

    private static readonly Lock Gate = new();
    private static string? _version;

    /// <summary>
    /// Loads FFmpeg once and returns its version (for example <c>"9.0.3"</c>).
    /// Idempotent: later calls return the cached version.
    /// </summary>
    /// <exception cref="AudioBackendException">FFmpeg is missing, incompatible or fails to load.</exception>
    public static string EnsureLoaded()
    {
        if (_version is { } cached)
        {
            return cached;
        }

        lock (Gate)
        {
            if (_version is not null)
            {
                return _version;
            }

            var searched = CandidateDirectories().ToList();
            var root = searched.FirstOrDefault(ContainsAllLibraries)
                ?? throw new AudioBackendException(
                    $"FFmpeg was not found. Expected {string.Join(", ", RequiredLibraries.Select(NativeFileName))} " +
                    $"in one of: {string.Join("; ", searched)}.");

            ffmpeg.RootPath = root;
            DynamicallyLoadedBindings.Initialize();

            // Dependencies first, so a failure names the library that is actually broken.
            CheckMajor(root, "avutil", static () => ffmpeg.avutil_version());
            CheckMajor(root, "swresample", static () => ffmpeg.swresample_version());
            CheckMajor(root, "avcodec", static () => ffmpeg.avcodec_version());
            CheckMajor(root, "avformat", static () => ffmpeg.avformat_version());

            _version = Call(root, "avutil", static () => ffmpeg.av_version_info());
            return _version;
        }
    }

    private static IEnumerable<string> CandidateDirectories()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") is string dirs)
        {
            foreach (var entry in dirs.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (TryGetFullPath(entry) is { } dir && seen.Add(dir))
                {
                    yield return dir;
                }
            }
        }

        var baseDir = Path.GetFullPath(AppContext.BaseDirectory);
        if (seen.Add(baseDir))
        {
            yield return baseDir;
        }
    }

    private static bool ContainsAllLibraries(string dir) =>
        RequiredLibraries.All(lib => File.Exists(Path.Combine(dir, NativeFileName(lib))));

    /// <summary>File name FFmpeg.AutoGen's function resolver uses for <paramref name="library"/>.</summary>
    private static string NativeFileName(string library)
    {
        var major = ffmpeg.LibraryVersionMap[library];
        if (OperatingSystem.IsWindows())
        {
            return $"{library}-{major}.dll";
        }

        return OperatingSystem.IsMacOS() ? $"lib{library}.{major}.dylib" : $"lib{library}.so.{major}";
    }

    /// <summary>Malformed search entries (invalid characters, too long) are skipped.</summary>
    private static string? TryGetFullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException
                                       or System.Security.SecurityException)
        {
            return null;
        }
    }

    private static void CheckMajor(string root, string library, Func<uint> version)
    {
        var expected = ffmpeg.LibraryVersionMap[library];
        var actual = (int)(Call(root, library, version) >> 16);
        if (actual != expected)
        {
            throw new AudioBackendException(
                $"FFmpeg {NativeFileName(library)} in '{root}' has major version {actual}; " +
                $"the bindings expect {expected}.");
        }
    }

    /// <summary>Invokes a binding, turning native load failures into <see cref="AudioBackendException"/>.</summary>
    private static T Call<T>(string root, string library, Func<T> function)
    {
        try
        {
            return function();
        }
        catch (Exception ex) when (ex is NotSupportedException or DllNotFoundException
                                       or EntryPointNotFoundException or BadImageFormatException)
        {
            throw new AudioBackendException(
                $"FFmpeg {NativeFileName(library)} in '{root}' could not be loaded " +
                $"(process architecture {RuntimeInformation.ProcessArchitecture}): {ex.Message}", ex);
        }
    }
}
