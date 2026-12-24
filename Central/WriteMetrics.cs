// The writer runs under the directory lock. Copy the recent window before sorting.
sealed class WriteMetrics
{
    readonly Queue<(long At, double Ms, int[] Sizes)> recent = new();
    long completed;
    public void Record(double ms, List<int>? sizes)
    {
        lock (recent)
        {
            var now = Environment.TickCount64;
            Trim(now);
            recent.Enqueue((now, ms, sizes?.ToArray() ?? []));
            completed++;
        }
    }

    void Trim(long now)
    {
        while (recent.TryPeek(out var point) && now - point.At >= 60000) recent.Dequeue();
    }

    public object Sample(double elapsedMs)
    {
        (long At, double Ms, int[] Sizes)[] window;
        long count;
        lock (recent)
        {
            Trim(Environment.TickCount64);
            window = recent.ToArray();
            count = completed;
            completed = 0;
        }
        var times = window.Select(x => x.Ms).Order().ToArray();
        var sizes = window.SelectMany(x => x.Sizes).Order().ToArray();
        double Percentile(double q) => times.Length == 0 ? 0 : Math.Round(times[(int)Math.Ceiling(q*times.Length)-1], 2);
        return new {
            perSecond = Math.Round(1000 * count / elapsedMs, 1), count = times.Length,
            p50 = Percentile(.50), p95 = Percentile(.95), max = Percentile(1),
            checkpointCount = sizes.Length, checkpointP50 = sizes.Length == 0 ? 0 : sizes[(sizes.Length-1)/2],
            checkpointMax = sizes.LastOrDefault()
        };
    }
}
