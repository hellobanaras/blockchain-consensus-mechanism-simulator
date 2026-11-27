using Consensus.Core.Simulation.Trace;

namespace Consensus.Core.Simulation.Engine;

/// <summary>
/// Turns a round's virtual timeline into a watchable one. Spans with messages in
/// flight or key events play in slow motion so a typical hop takes about
/// <see cref="FlightWallMs"/>; quiet spans (mining, waiting on a timeout) are
/// compressed. Server pacing and browser playback both follow the same segments.
/// </summary>
public static class Pacer
{
    public const double FlightWallMs = 700;
    private const double EventHoldWallMs = 260;
    private const double MinIdleWallMs = 160;
    private const double MaxIdleWallMs = 900;
    public const double MaxRoundWallMs = 14000;
    public const double MinRoundWallMs = 900;

    public static List<double[]> Compute(RoundTrace trace, double typicalLatencyMs, bool autoPace)
    {
        var t0 = trace.StartT;
        var t1 = Math.Max(trace.EndT, t0 + 1);
        if (!autoPace) return [[t0, t1, 1.0]];

        var focusRate = Math.Max(typicalLatencyMs, 1) / FlightWallMs;
        var hold = EventHoldWallMs * focusRate;
        var spans = new List<(double A, double B)>();
        foreach (var e in trace.Events)
        {
            switch (e.Kind)
            {
                case TraceKind.RoundStart:
                case TraceKind.RoundEnd:
                case TraceKind.TimerStart:
                    continue;
                case TraceKind.MsgSend when e.Arrive.HasValue:
                    spans.Add((e.T, Math.Max(e.Arrive.Value, e.T + hold)));
                    break;
                default:
                    spans.Add((e.T - hold / 2, e.T + hold));
                    break;
            }
        }

        var merged = new List<(double A, double B)>();
        foreach (var (a, b) in spans.Select(s => (Math.Max(t0, s.A), Math.Min(t1, s.B))).Where(s => s.Item2 > s.Item1).OrderBy(s => s.Item1))
        {
            if (merged.Count > 0 && a <= merged[^1].B) merged[^1] = (merged[^1].A, Math.Max(merged[^1].B, b));
            else merged.Add((a, b));
        }

        var segments = new List<double[]>();
        var cursor = t0;
        foreach (var (a, b) in merged)
        {
            if (a > cursor) segments.Add(Idle(cursor, a, focusRate));
            segments.Add([cursor > a ? cursor : a, b, focusRate]);
            cursor = b;
        }
        if (cursor < t1) segments.Add(Idle(cursor, t1, focusRate));

        var wall = segments.Sum(s => (s[1] - s[0]) / s[2]);
        var scale = wall > MaxRoundWallMs ? wall / MaxRoundWallMs : wall < MinRoundWallMs ? wall / MinRoundWallMs : 1;
        foreach (var s in segments)
        {
            s[0] = TraceJson.R(s[0]);
            s[1] = TraceJson.R(s[1]);
            s[2] = Math.Round(s[2] * scale, 6);
        }
        return segments.Where(s => s[1] > s[0]).ToList();
    }

    private static double[] Idle(double a, double b, double focusRate)
    {
        var gap = b - a;
        var wall = Math.Clamp(gap / (focusRate * 25), MinIdleWallMs, MaxIdleWallMs);
        return [a, b, Math.Max(gap / wall, focusRate)];
    }

    /// <summary>Wall-clock milliseconds to play from virtual <paramref name="from"/> to <paramref name="to"/>.</summary>
    public static double WallMs(IReadOnlyList<double[]>? pace, double from, double to, double userRate)
    {
        if (to <= from) return 0;
        userRate = Math.Max(userRate, 0.01);
        if (pace == null || pace.Count == 0) return (to - from) / userRate;
        var total = 0.0;
        foreach (var s in pace)
        {
            var a = Math.Max(s[0], from);
            var b = Math.Min(s[1], to);
            if (b > a) total += (b - a) / (s[2] * userRate);
        }
        return total;
    }

    /// <summary>Virtual time reached after playing <paramref name="wallMs"/> from <paramref name="from"/>.</summary>
    public static double Advance(IReadOnlyList<double[]>? pace, double from, double wallMs, double userRate)
    {
        userRate = Math.Max(userRate, 0.01);
        if (pace == null || pace.Count == 0) return from + wallMs * userRate;
        var t = from;
        var remaining = wallMs;
        foreach (var s in pace)
        {
            if (s[1] <= t) continue;
            var a = Math.Max(s[0], t);
            var rate = s[2] * userRate;
            var segmentWall = (s[1] - a) / rate;
            if (remaining <= segmentWall) return a + remaining * rate;
            remaining -= segmentWall;
            t = s[1];
        }
        return t;
    }

    /// <summary>Instantaneous playback rate at virtual time <paramref name="t"/>.</summary>
    public static double RateAt(IReadOnlyList<double[]>? pace, double t)
    {
        if (pace == null || pace.Count == 0) return 1;
        foreach (var s in pace)
            if (t >= s[0] && t < s[1]) return s[2];
        return pace[^1][2];
    }
}
