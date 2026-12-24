namespace Overlayer.TagImpl;

/// <summary>
/// The sum of <c>exp(-age)</c> over the events of the last <paramref name="window"/> seconds, at most
/// <paramref name="capacity"/> of them. The sum itself decays like each event, so nothing is added up again.
/// </summary>
internal sealed class DecayingCounter(int capacity, double window) {
    private readonly double[] times = new double[capacity];
    private int first;
    private int count;
    private double sum;
    private double at;

    /// <summary>Times never go back.</summary>
    internal void Add(double time) {
        Advance(time);
        if (count == times.Length) {
            RemoveFirst();
        }
        times[(first + count++) % times.Length] = at;
        sum += 1;
    }

    internal double Sum(double now) {
        Advance(now);
        return sum;
    }

    private void Advance(double now) {
        if (now > at) {
            sum *= Math.Exp(at - now);
            at = now;
        }
        while (count > 0 && at - times[first] > window) {
            RemoveFirst();
        }
    }

    private void RemoveFirst() {
        sum -= Math.Exp(times[first] - at);
        first = (first + 1) % times.Length;
        if (--count == 0) {
            // Rounding errors end here.
            sum = 0;
        }
    }
}
