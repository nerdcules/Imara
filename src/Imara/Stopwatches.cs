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
        Say(part);
    }

    /// <summary>Tells the VS Code extension, which sets IMARA_PROGRESS, how far a run is: a line on the error stream with a part that is done, or how much of it.
    /// Holds only Imara's own words and numbers, like the rest of this class.</summary>
    public static void Say(string part, int done = 0, int of = 0)
    {
        if (IsHeard)
        {
            Console.Error.WriteLine(of > 0 ? $"imara-progress {part} {done} {of}" : $"imara-progress {part}");
        }
    }

    private static readonly bool IsHeard = Environment.GetEnvironmentVariable("IMARA_PROGRESS") == "1";

    public Performance ToJson()
    {
        using var self = Process.GetCurrentProcess();
        return new(_parts, self.PeakWorkingSet64 / (1024 * 1024));
    }
}

/// <summary>What <see cref="Stopwatches"/> measured, as it stands in the JSON output.</summary>
internal sealed record Performance(IReadOnlyDictionary<string, long> Milliseconds, long PeakMemoryMb);
