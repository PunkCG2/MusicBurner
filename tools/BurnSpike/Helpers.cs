using System.Globalization;
using MusicBurner.Optical;

namespace BurnSpike;

/// <summary>Orders file names with digit runs compared numerically ("2 x" before "10 x"), case-insensitive.</summary>
internal sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();

    public int Compare(string? x, string? y)
    {
        if (x is null || y is null)
        {
            return x is null ? (y is null ? 0 : -1) : 1;
        }

        int i = 0, j = 0;
        while (i < x.Length && j < y.Length)
        {
            if (char.IsAsciiDigit(x[i]) && char.IsAsciiDigit(y[j]))
            {
                var si = i;
                var sj = j;
                while (i < x.Length && char.IsAsciiDigit(x[i]))
                {
                    i++;
                }

                while (j < y.Length && char.IsAsciiDigit(y[j]))
                {
                    j++;
                }

                var a = x[si..i].TrimStart('0');
                var b = y[sj..j].TrimStart('0');
                var c = a.Length != b.Length ? a.Length.CompareTo(b.Length) : string.CompareOrdinal(a, b);
                if (c != 0)
                {
                    return c;
                }
            }
            else
            {
                var c = string.Compare(x[i].ToString(), y[j].ToString(), CultureInfo.InvariantCulture, CompareOptions.IgnoreCase);
                if (c != 0)
                {
                    return c;
                }

                i++;
                j++;
            }
        }

        var rest = (x.Length - i).CompareTo(y.Length - j);
        return rest != 0 ? rest : string.CompareOrdinal(x, y);
    }
}

/// <summary>Synchronous burn/verify progress: one line per phase, percentage updated in place, logged every 10 %.</summary>
internal sealed class PhaseProgress : IProgress<BurnProgress>
{
    private BurnPhase? _phase;
    private int _percent = -1;
    private int _logged = -1;

    public void Report(BurnProgress value)
    {
        var pct = (int)Math.Floor(Math.Clamp(value.Fraction, 0, 1) * 100);
        if (value.Phase != _phase)
        {
            _phase = value.Phase;
            _percent = -1;
            _logged = -1;
            Log.Line($"-- phase {value.Phase}");
        }

        if (pct == _percent)
        {
            return;
        }

        _percent = pct;
        var log = pct / 10 != _logged;
        if (log)
        {
            _logged = pct / 10;
        }

        Log.Progress(string.Create(CultureInfo.InvariantCulture, $"   {value.Phase,-10} {pct,3}%"), log);
    }
}

/// <summary>Synchronous 0..1 progress for the image build.</summary>
internal sealed class FractionProgress(string label) : IProgress<double>
{
    private int _percent = -1;

    public void Report(double value)
    {
        var pct = (int)Math.Floor(Math.Clamp(value, 0, 1) * 100);
        if (pct == _percent)
        {
            return;
        }

        _percent = pct;
        Log.Progress(string.Create(CultureInfo.InvariantCulture, $"   {label} {pct,3}%"), pct % 10 == 0);
    }
}
