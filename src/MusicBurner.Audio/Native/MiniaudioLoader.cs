using System.Reflection;
using System.Runtime.InteropServices;

namespace MusicBurner.Audio.Native;

/// <summary>
/// Locates and loads <c>mbaudio</c>, the miniaudio playback shim shipped with the app (native/miniaudio).
/// </summary>
/// <remarks>
/// Same search order as <see cref="FfmpegLoader"/>: the first directory containing the library among
/// <c>AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES")</c> (in a single-file self-extracting publish this
/// includes the extraction folder) and then <see cref="AppContext.BaseDirectory"/>. The library is loaded by
/// full path and a <see cref="NativeLibrary.SetDllImportResolver"/> hook maps the <c>mbaudio</c> P/Invokes of
/// this assembly to it.
/// </remarks>
public static class MiniaudioLoader
{
    /// <summary>Library name used by the P/Invoke declarations (<see cref="MbAudio"/>).</summary>
    internal const string LibraryName = "mbaudio";

    private static readonly Lock Gate = new();
    private static nint _handle;
    private static string? _version;

    /// <summary>
    /// Loads mbaudio once and returns the miniaudio version it was built from (for example <c>"0.11.26"</c>).
    /// Idempotent: later calls return the cached version.
    /// </summary>
    /// <exception cref="AudioBackendException">mbaudio is missing or fails to load.</exception>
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

            if (_handle == 0)
            {
                var fileName = NativeFileName();
                var searched = CandidateDirectories().ToList();
                var path = searched.Select(dir => Path.Combine(dir, fileName)).FirstOrDefault(File.Exists)
                    ?? throw new AudioBackendException(
                        $"miniaudio was not found. Expected {fileName} in one of: {string.Join("; ", searched)}.");

                try
                {
                    _handle = NativeLibrary.Load(path);
                }
                catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException)
                {
                    throw new AudioBackendException(
                        $"miniaudio '{path}' could not be loaded " +
                        $"(process architecture {RuntimeInformation.ProcessArchitecture}): {ex.Message}", ex);
                }

                // At most one resolver per assembly; _handle != 0 guarantees this runs once.
                NativeLibrary.SetDllImportResolver(typeof(MiniaudioLoader).Assembly, Resolve);
            }

            try
            {
                _version = Marshal.PtrToStringUTF8(MbAudio.mbp_version())
                    ?? throw new AudioBackendException("mbaudio returned no miniaudio version.");
            }
            catch (EntryPointNotFoundException ex)
            {
                throw new AudioBackendException($"mbaudio is not the expected build: {ex.Message}", ex);
            }

            return _version;
        }
    }

    private static nint Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath) =>
        libraryName == LibraryName ? _handle : 0;

    private static string NativeFileName()
    {
        if (OperatingSystem.IsWindows())
        {
            return $"{LibraryName}.dll";
        }

        return OperatingSystem.IsMacOS() ? $"lib{LibraryName}.dylib" : $"lib{LibraryName}.so";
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
}

/// <summary>Exports of the mbaudio shim (native/miniaudio/mbaudio.c). All return <c>ma_result</c>: 0 = success.</summary>
internal static unsafe partial class MbAudio
{
    /// <summary><c>mbp_notify_fn</c> event: the device stopped without <c>mbp_stop</c>/<c>mbp_close</c>.</summary>
    public const int EventDeviceLost = 1;

    [LibraryImport(MiniaudioLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    public static partial int mbp_open(
        int nullBackend,
        delegate* unmanaged[Cdecl]<void*, short*, uint, void> fill,
        delegate* unmanaged[Cdecl]<void*, int, void> notify,
        void* user,
        nint* handle);

    [LibraryImport(MiniaudioLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    public static partial int mbp_start(nint handle);

    [LibraryImport(MiniaudioLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    public static partial int mbp_stop(nint handle);

    [LibraryImport(MiniaudioLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    public static partial void mbp_close(nint handle);

    [LibraryImport(MiniaudioLoader.LibraryName)]
    [UnmanagedCallConv(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    public static partial nint mbp_version();
}
