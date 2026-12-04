// MmcCapture: records real drive responses as JSON fixtures for FakeTransport (plan T2, Step 6).
// Read-only: it sends no WRITE, BLANK, MODE SELECT or exclusive-access command.
//
// Usage: dotnet run --project tools/MmcCapture -- --out <dir> [--drive <letter>:]
// Each command produces <dir>/<name>.json = { "cdb": "hex", "dataIn": "hex", "sense": "hex" }.
// "dataIn" holds only the bytes transferred; "sense" is the 18-byte sense buffer, or "" when the command succeeded.

using System.Globalization;
using System.Text.Json;
using MusicBurner.Optical;
using MusicBurner.Platform.Windows;

string? outDir = null;
string? driveLetter = null;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--out" when i + 1 < args.Length:
            outDir = args[++i];
            break;
        case "--drive" when i + 1 < args.Length:
            driveLetter = args[++i];
            break;
        default:
            Console.Error.WriteLine($"Unknown argument: {args[i]}");
            return 2;
    }
}

if (outDir is null)
{
    Console.Error.WriteLine("Usage: MmcCapture --out <dir> [--drive <letter>:]");
    return 2;
}

using var watcher = new ImapiDriveWatcher();
if (watcher.Drives.Count == 0)
{
    Console.Error.WriteLine("No optical drive found.");
    return 1;
}

DriveId drive;
if (driveLetter is null)
{
    drive = watcher.Drives[0];
}
else
{
    var tag = "(" + driveLetter.TrimEnd('\\', ':').ToUpperInvariant() + ":\\)";
    var match = watcher.Drives.FirstOrDefault(d => d.DisplayName.EndsWith(tag, StringComparison.Ordinal));
    if (match is null)
    {
        Console.Error.WriteLine($"Drive {driveLetter} not found. Present: {string.Join(", ", watcher.Drives.Select(d => d.DisplayName))}");
        return 1;
    }

    drive = match;
}

Directory.CreateDirectory(outDir);
using var transport = watcher.Open(drive);
Console.WriteLine($"Drive: {drive.DisplayName}");
Console.WriteLine($"Unique id: {drive.Id}");
Console.WriteLine($"MaxTransferBytes: {transport.MaxTransferBytes}");

// name, CDB, allocation length (0 = no data phase).
(string Name, byte[] Cdb, int Alloc)[] commands =
[
    ("test-unit-ready", [0x00, 0, 0, 0, 0, 0], 0),
    // INQUIRY, standard data, 36 bytes.
    ("inquiry", [0x12, 0, 0, 0, 0x24, 0], 0x24),
    // GET CONFIGURATION, RT=00b (all features), starting feature 0, allocation 0x8000.
    ("get-configuration", [0x46, 0x00, 0, 0, 0, 0, 0, 0x80, 0x00, 0], 0x8000),
    // READ DISC INFORMATION, data type 000b, allocation 0x0800.
    ("read-disc-information", [0x51, 0, 0, 0, 0, 0, 0, 0x08, 0x00, 0], 0x0800),
    // READ TOC/PMA/ATIP format 0 (TOC), LBA addressing, track 0, allocation 0x0800.
    ("read-toc-format0", [0x43, 0x00, 0x00, 0, 0, 0, 0, 0x08, 0x00, 0], 0x0800),
    // READ TOC/PMA/ATIP format 4 (ATIP), MSF=1, allocation 0x0800.
    ("read-atip-format4", [0x43, 0x02, 0x04, 0, 0, 0, 0, 0x08, 0x00, 0], 0x0800),
    // READ TOC/PMA/ATIP format 5 (CD-Text), allocation 0x8000.
    ("read-toc-format5", [0x43, 0x00, 0x05, 0, 0, 0, 0, 0x80, 0x00, 0], 0x8000),
    // GET PERFORMANCE, type 03h (write speed descriptors), up to 32 descriptors: 8 + 32*16 bytes.
    ("get-performance-type03", [0xAC, 0x00, 0, 0, 0, 0, 0, 0, 0x00, 0x20, 0x03, 0], 8 + (32 * 16)),
    // MODE SENSE(10), current values, page 05h (write parameters), allocation 0x0100.
    ("mode-sense-page05", [0x5A, 0x00, 0x05, 0, 0, 0, 0, 0x01, 0x00, 0], 0x0100),
    // MODE SENSE(10), current values, page 2Ah (capabilities), allocation 0x0100.
    ("mode-sense-page2a", [0x5A, 0x00, 0x2A, 0, 0, 0, 0, 0x01, 0x00, 0], 0x0100),
    // GET EVENT STATUS NOTIFICATION, polled, media class (10h), allocation 8.
    ("get-event-status-media", [0x4A, 0x01, 0, 0, 0x10, 0, 0, 0x00, 0x08, 0], 8),
];

var json = new JsonSerializerOptions { WriteIndented = true };
var failures = 0;
foreach (var (name, cdb, alloc) in commands)
{
    var data = new byte[alloc];
    MmcResult result;
    try
    {
        result = transport.Execute(cdb, data, ReadOnlySpan<byte>.Empty, TimeSpan.FromSeconds(10));
    }
    catch (OpticalException ex)
    {
        Console.WriteLine($"{name,-24} EXCEPTION {ex.Message}");
        failures++;
        continue;
    }

    var sense = result.Ok
        ? string.Empty
        : Convert.ToHexString(new byte[] { 0x70, 0, result.Sense.Key, 0, 0, 0, 0, 10, 0, 0, 0, 0, result.Sense.Asc, result.Sense.Ascq, 0, 0, 0, 0 });
    var fixture = new Dictionary<string, string>
    {
        ["cdb"] = Convert.ToHexString(cdb),
        ["dataIn"] = Convert.ToHexString(data, 0, result.BytesTransferred),
        ["sense"] = sense,
    };
    File.WriteAllText(Path.Combine(outDir, name + ".json"), JsonSerializer.Serialize(fixture, json) + "\n");

    var status = result.Ok
        ? "OK"
        : string.Create(CultureInfo.InvariantCulture, $"CHECK {result.Sense.Key:X2}/{result.Sense.Asc:X2}/{result.Sense.Ascq:X2}");
    Console.WriteLine($"{name,-24} {status,-16} {result.BytesTransferred,6} bytes");
}

return failures == 0 ? 0 : 1;
