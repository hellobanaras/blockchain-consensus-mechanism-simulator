namespace Consensus.Core.Simulation.Engine;

/// <summary>Virtual-time event queue; ties run in scheduling order so planning is deterministic.</summary>
public sealed class EventQueue
{
    private readonly PriorityQueue<Action<double>, (double T, long Seq)> _queue = new();
    private long _seq;

    public double Time { get; private set; }
    public int Processed { get; private set; }
    public int Pending => _queue.Count;

    public void At(double t, Action<double> action) => _queue.Enqueue(action, (t, _seq++));

    /// <summary>Runs events up to <paramref name="limit"/>; returns false if it stopped early.</summary>
    public bool Run(double limit, Func<bool>? stop = null, int maxEvents = 250_000)
    {
        while (_queue.TryPeek(out _, out var priority))
        {
            if (priority.T > limit || Processed >= maxEvents) return false;
            var action = _queue.Dequeue();
            Time = priority.T;
            Processed++;
            action(priority.T);
            if (stop != null && stop()) return true;
        }
        return true;
    }
}
