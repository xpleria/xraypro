using System.Diagnostics;

namespace Xpleria.Xraypro.Geo.Rules;

// Reports the time of each stage to a measuring run; without a listener it does nothing.
internal sealed class Laps(Action<string>? trace, string of)
{
    private long _from = Stopwatch.GetTimestamp();

    public void Done(string stage)
    {
        trace?.Invoke(FormattableString.Invariant(
            $"  stage {of} {stage}: {Stopwatch.GetElapsedTime(_from).TotalSeconds:F2} s"));
        _from = Stopwatch.GetTimestamp();
    }
}
