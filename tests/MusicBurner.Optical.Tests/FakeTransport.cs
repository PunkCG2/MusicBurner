using System.Globalization;
using System.Text.Json;

namespace MusicBurner.Optical.Tests;

/// <summary>One command observed by <see cref="FakeTransport"/>.</summary>
/// <param name="Index">1-based position of the call among all <c>Execute</c> calls.</param>
/// <param name="Cdb">Copy of the CDB.</param>
/// <param name="DataOut">Copy of the data sent to the drive (empty for data-in commands).</param>
/// <param name="DataInLength">Size of the data-in buffer offered by the caller.</param>
/// <param name="Timeout">Timeout requested by the caller.</param>
public sealed record FakeCall(int Index, byte[] Cdb, byte[] DataOut, int DataInLength, TimeSpan Timeout)
{
    /// <summary>Operation code (CDB byte 0).</summary>
    public byte Opcode => Cdb[0];
}

/// <summary>Scripted reply to one command: data returned to the host and optional CHECK CONDITION sense.</summary>
public sealed record FakeResponse(byte[]? DataIn = null, MmcSense? Sense = null)
{
    /// <summary>Successful reply with no data.</summary>
    public static FakeResponse Ok { get; } = new();

    /// <summary>Successful reply returning <paramref name="data"/>.</summary>
    public static FakeResponse Data(byte[] data) => new(data);

    /// <summary>CHECK CONDITION with the given sense.</summary>
    public static FakeResponse Check(byte key, byte asc, byte ascq) => new(null, new MmcSense(key, asc, ascq));

    /// <summary>CHECK CONDITION with RECOVERED ERROR (SK 1h): the command completed and <paramref name="data"/> is
    /// transferred, but the transport reports Ok=false with the sense.</summary>
    public static FakeResponse Recovered(byte asc, byte ascq, byte[]? data = null) => new(data, new MmcSense(1, asc, ascq));
}

/// <summary>
/// In-memory <see cref="IMmcTransport"/> for tests. Replays fixtures (JSON <c>[{ "cdb", "dataIn", "sense" }]</c>, hex
/// strings), scripted responders, and can throw on a chosen call. Records every CDB sent and the exclusive-access
/// lifecycle in <see cref="Events"/>. Unmatched commands succeed with no data.
/// </summary>
public sealed class FakeTransport : IMmcTransport
{
    private readonly List<Rule> _rules = [];
    private readonly List<(Func<FakeCall, bool> When, Func<Exception> Make)> _throws = [];

    /// <summary>All executed commands, in order.</summary>
    public List<FakeCall> Calls { get; } = [];

    /// <summary>Ordered log: "acquire", "release", "dispose" and "cmd XX" (hex opcode) entries.</summary>
    public List<string> Events { get; } = [];

    /// <inheritdoc />
    public int MaxTransferBytes { get; set; } = 65536;

    /// <summary>True between <see cref="AcquireExclusive"/> and <see cref="ReleaseExclusive"/>.</summary>
    public bool ExclusiveHeld { get; private set; }

    /// <summary>Opcodes of all executed commands.</summary>
    public IReadOnlyList<byte> Opcodes => Calls.Select(c => c.Opcode).ToList();

    /// <summary>Calls whose opcode is <paramref name="opcode"/>.</summary>
    public IReadOnlyList<FakeCall> CallsOf(byte opcode) => Calls.Where(c => c.Opcode == opcode).ToList();

    /// <summary>Registers a persistent responder for commands matching <paramref name="match"/>. Later rules win.</summary>
    public FakeTransport On(Func<byte[], bool> match, Func<FakeCall, FakeResponse> responder)
    {
        _rules.Add(new Rule(match, responder, Once: false, ScriptPriority));
        return this;
    }

    /// <summary>Registers a one-shot responder; consumed by the first matching command. Later rules win.</summary>
    public FakeTransport Once(Func<byte[], bool> match, FakeResponse response)
    {
        _rules.Add(new Rule(match, _ => response, Once: true, ScriptPriority));
        return this;
    }

    /// <summary>Persistent reply for every command with <paramref name="opcode"/>.</summary>
    public FakeTransport On(byte opcode, FakeResponse response) => On(c => c[0] == opcode, _ => response);

    /// <summary>Persistent data reply for every command with <paramref name="opcode"/>.</summary>
    public FakeTransport On(byte opcode, byte[] dataIn) => On(opcode, FakeResponse.Data(dataIn));

    /// <summary>Makes <see cref="Execute"/> throw on the <paramref name="n"/>-th call (1-based, counting all commands).</summary>
    public FakeTransport ThrowOnCall(int n, Exception? ex = null) =>
        ThrowWhen(c => c.Index == n, () => ex ?? new IOException($"Fake transport failure on call {n}"));

    /// <summary>Makes <see cref="Execute"/> throw whenever <paramref name="when"/> holds.</summary>
    public FakeTransport ThrowWhen(Func<FakeCall, bool> when, Func<Exception> make)
    {
        _throws.Add((when, make));
        return this;
    }

    /// <summary>Loads fixture entries: one object <c>{ "cdb": "hex", "dataIn": "hex", "sense": "hex" }</c> or an array of
    /// them. A command matches an entry with the same CDB; failing that, one with the same opcode and selector bytes
    /// (format/page/feature/type); failing that, one with the same opcode. Fixtures recorded with other allocation
    /// lengths therefore still replay. Scripted rules (<see cref="On(Func{byte[], bool}, Func{FakeCall, FakeResponse})"/>)
    /// take precedence over fixtures.</summary>
    public static FakeTransport FromJson(string json) => new FakeTransport().LoadJson(json);

    /// <summary>Loads a fixture file in the JSON format of <see cref="FromJson"/>.</summary>
    public static FakeTransport FromFile(string path) => FromJson(File.ReadAllText(path));

    /// <summary>Loads every <c>*.json</c> fixture of a set directory (e.g. tests/fixtures/gu90n/blank-cdr).</summary>
    public static FakeTransport FromDirectory(string dir)
    {
        var fake = new FakeTransport();
        foreach (var file in Directory.GetFiles(dir, "*.json").Order(StringComparer.Ordinal))
        {
            fake.LoadJson(File.ReadAllText(file));
        }

        return fake;
    }

    /// <summary>Adds fixture entries to this transport (see <see cref="FromJson"/>).</summary>
    public FakeTransport LoadJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var entries = doc.RootElement.ValueKind == JsonValueKind.Array
            ? doc.RootElement.EnumerateArray().ToList()
            : [doc.RootElement];
        foreach (var e in entries)
        {
            var cdb = Hex(e.GetProperty("cdb").GetString());
            var data = e.TryGetProperty("dataIn", out var d) ? Hex(d.GetString()) : [];
            var senseBytes = e.TryGetProperty("sense", out var s) ? Hex(s.GetString()) : [];
            var sense = ParseSense(senseBytes);
            var response = new FakeResponse(data, sense == default(MmcSense) ? null : sense);
            var selector = Selector(cdb);
            var opcode = cdb[0];

            _rules.Add(new Rule(c => c[0] == opcode, _ => response, Once: false, Priority: 0));
            _rules.Add(new Rule(c => Selector(c).SequenceEqual(selector), _ => response, Once: false, Priority: 1));
            _rules.Add(new Rule(c => c.AsSpan().SequenceEqual(cdb), _ => response, Once: false, Priority: 2));
        }

        return this;
    }

    /// <summary>When set, <see cref="AcquireExclusive"/> throws it (e.g. another app holds the drive).</summary>
    public Exception? AcquireFailure { get; set; }

    /// <inheritdoc />
    public void AcquireExclusive(string appName)
    {
        if (AcquireFailure is { } failure)
        {
            Events.Add("acquire-failed");
            throw failure;
        }

        ExclusiveHeld = true;
        Events.Add("acquire");
    }

    /// <inheritdoc />
    public void ReleaseExclusive()
    {
        ExclusiveHeld = false;
        Events.Add("release");
    }

    /// <inheritdoc />
    public MmcResult Execute(ReadOnlySpan<byte> cdb, Span<byte> dataIn, ReadOnlySpan<byte> dataOut, TimeSpan timeout)
    {
        var call = new FakeCall(Calls.Count + 1, cdb.ToArray(), dataOut.ToArray(), dataIn.Length, timeout);
        Calls.Add(call);
        Events.Add($"cmd {call.Opcode:X2}");

        foreach (var (when, make) in _throws)
        {
            if (when(call))
            {
                throw make();
            }
        }

        if (dataIn.Length > MaxTransferBytes || dataOut.Length > MaxTransferBytes)
        {
            // Mirrors the IMAPI2 transport: oversize transfers fail with E_INVALIDARG and no sense data.
            throw new OpticalException($"Transfer of {Math.Max(dataIn.Length, dataOut.Length)} bytes exceeds {MaxTransferBytes}");
        }

        var response = FakeResponse.Ok;
        var best = -1;
        for (var i = _rules.Count - 1; i >= 0; i--)
        {
            if ((best < 0 || _rules[i].Priority > _rules[best].Priority) && _rules[i].Match(call.Cdb))
            {
                best = i;
            }
        }

        if (best >= 0)
        {
            var rule = _rules[best];
            response = rule.Responder(call);
            if (rule.Once)
            {
                _rules.RemoveAt(best);
            }
        }

        if (response.Sense is { Key: not 1 } sense)
        {
            return new MmcResult(false, sense, 0);
        }

        var n = 0;
        if (response.DataIn is { } data)
        {
            n = Math.Min(data.Length, dataIn.Length);
            data.AsSpan(0, n).CopyTo(dataIn);
        }
        else
        {
            n = dataOut.Length;
        }

        return response.Sense is { } recovered ? new MmcResult(false, recovered, n) : new MmcResult(true, default, n);
    }

    /// <inheritdoc />
    public void Dispose() => Events.Add("dispose");

    /// <summary>Parses a hex string, ignoring spaces.</summary>
    public static byte[] Hex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return [];
        }

        var clean = new string(hex.Where(Uri.IsHexDigit).ToArray());
        var bytes = new byte[clean.Length / 2];
        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] = byte.Parse(clean.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }

        return bytes;
    }

    // Sense in fixtures is either SK/ASC/ASCQ (3 bytes) or full fixed/descriptor sense data (SPC-4 §4.5).
    private static MmcSense? ParseSense(byte[] s)
    {
        // Empty or all-zero sense (e.g. a zero-filled buffer) means the command succeeded.
        if (s.All(b => b == 0))
        {
            return null;
        }

        if (s.Length == 3)
        {
            return new MmcSense(s[0], s[1], s[2]);
        }

        var code = s[0] & 0x7F;
        if (code is 0x72 or 0x73)
        {
            return new MmcSense((byte)(s[1] & 0x0F), s.Length > 2 ? s[2] : (byte)0, s.Length > 3 ? s[3] : (byte)0);
        }

        return new MmcSense((byte)(s[2] & 0x0F), s.Length > 12 ? s[12] : (byte)0, s.Length > 13 ? s[13] : (byte)0);
    }

    // Bytes that select *what* a command returns, excluding allocation lengths.
    private static byte[] Selector(byte[] cdb) => cdb[0] switch
    {
        0x43 => [cdb[0], (byte)(cdb[2] & 0x0F), cdb[6]],       // READ TOC/PMA/ATIP: format, track
        0x5A => [cdb[0], (byte)(cdb[2] & 0x3F)],                // MODE SENSE(10): page code
        0x46 => [cdb[0], (byte)(cdb[1] & 0x03), cdb[2], cdb[3]], // GET CONFIGURATION: RT, starting feature
        0xAC => [cdb[0], cdb[10]],                              // GET PERFORMANCE: type
        0x51 => [cdb[0], (byte)(cdb[1] & 0x07)],                // READ DISC INFORMATION: data type
        0x4A => [cdb[0], cdb[4]],                               // GET EVENT STATUS NOTIFICATION: class
        _ => [cdb[0]],
    };

    private const int ScriptPriority = 3;

    private sealed record Rule(Func<byte[], bool> Match, Func<FakeCall, FakeResponse> Responder, bool Once, int Priority);
}
