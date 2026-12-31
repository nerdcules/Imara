using System.Diagnostics;

namespace Imara;

/// <summary>How long each part of a run took, for the diagnostic log. Holds only Imara's own words and numbers, never anything from the code it reads.</summary>
internal sealed class Stopwatches
{
    private readonly Dictionary<string, long> _parts = [];
    private long _last = Stopwatch.GetTimestamp();

    /// <summary>Counts the time since the last call, or since the start, towards a part.</summary>
    public void Done(string part)
    {
        var now = Stopwatch.GetTimestamp();
        _parts[part] = _parts.GetValueOrDefault(part) + (long)Stopwatch.GetElapsedTime(_last, now).TotalMilliseconds;
        _last = now;
    }

    public object ToJson()
    {
        using var self = Process.GetCurrentProcess();
        return new { Milliseconds = _parts, PeakMemoryMb = self.PeakWorkingSet64 / (1024 * 1024) };
    }
}
