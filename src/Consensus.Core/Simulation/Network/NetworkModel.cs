using Consensus.Core.Enums;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Core.Simulation.Network;

/// <summary>Result of routing one point-to-point message.</summary>
public readonly record struct Delivery(bool Delivered, double ArriveT, double DropT, double DropFraction);

/// <summary>
/// Owns all simulated timing: topology, per-link latency, partitions, crashed nodes and
/// stage layout. Every random draw comes from a seeded stream and happens in call order,
/// so a single-threaded planner gets identical timings for identical seeds.
/// </summary>
public sealed class NetworkModel
{
    private const double Unreachable = double.PositiveInfinity;

    private readonly List<int>[] _adjacency;
    private readonly Dictionary<long, double> _linkLatency = new();
    private readonly List<(int A, int B, double LatencyMs)> _links = new();
    private readonly (double X, double Y)[] _positions;
    private readonly Random _jitterRng;
    private readonly double _jitter;
    private readonly bool[] _down;
    private int[]? _groupOf;
    private double[,] _distance = new double[0, 0];
    private int[,] _nextHop = new int[0, 0];

    public int NodeCount { get; }
    public NetworkTopologyType Topology { get; }
    public double BaseLatencyMs { get; }
    public double LatencyScale { get; private set; } = 1.0;
    public IReadOnlyList<(int A, int B, double LatencyMs)> Links => _links;
    public int[][]? Partition { get; private set; }

    private NetworkModel(int nodeCount, NetworkTopologyType topology, double baseLatencyMs, double jitter, int seed)
    {
        NodeCount = nodeCount;
        Topology = topology;
        BaseLatencyMs = Math.Max(1, baseLatencyMs);
        _jitter = Math.Clamp(jitter, 0, 0.5);
        _adjacency = Enumerable.Range(0, nodeCount).Select(_ => new List<int>()).ToArray();
        _down = new bool[nodeCount];
        _positions = new (double, double)[nodeCount];
        _jitterRng = new Random(unchecked(seed * 31 + 7));
    }

    public static NetworkModel Create(int nodeCount, NetworkTopologyType topology, double baseLatencyMs, double jitter, int seed)
    {
        var model = new NetworkModel(nodeCount, topology, baseLatencyMs, jitter, seed);
        var topoRng = new Random(unchecked(seed * 17 + 3));
        model.BuildTopology(topoRng);
        model.EnsureConnected(topoRng);
        model.BuildLayout();
        model.RecomputeRoutes();
        return model;
    }

    public IReadOnlyList<int> Neighbors(int node) => _adjacency[node];

    public (double X, double Y) Position(int node) => _positions[node];

    public bool IsDown(int node) => _down[node];

    public double LinkLatency(int a, int b) =>
        _linkLatency.TryGetValue(Key(a, b), out var latency) ? latency * LatencyScale : Unreachable;

    public double PathLatency(int from, int to) => from == to ? 0 : _distance[from, to] * LatencyScale;

    /// <summary>Largest finite shortest-path latency; used to size protocol timeouts.</summary>
    public double Diameter()
    {
        var max = 0.0;
        for (var i = 0; i < NodeCount; i++)
        for (var j = 0; j < NodeCount; j++)
        {
            var d = _distance[i, j];
            if (!double.IsInfinity(d) && d > max) max = d;
        }
        return max * LatencyScale;
    }

    public bool Reachable(int from, int to) =>
        from == to ? !_down[from] : !_down[from] && !_down[to] && !double.IsInfinity(_distance[from, to]);

    public void SetDown(int node, bool down)
    {
        if (_down[node] == down) return;
        _down[node] = down;
        RecomputeRoutes();
    }

    public void SetLatencyScale(double scale) => LatencyScale = Math.Clamp(scale, 0.1, 20);

    /// <summary>Splits the network into groups; links between groups carry nothing.</summary>
    public void SetPartition(int[][]? groups)
    {
        if (groups == null || groups.Length < 2)
        {
            Partition = null;
            _groupOf = null;
        }
        else
        {
            Partition = groups.Select(g => g.OrderBy(x => x).ToArray()).ToArray();
            _groupOf = new int[NodeCount];
            Array.Fill(_groupOf, -1);
            for (var g = 0; g < Partition.Length; g++)
                foreach (var node in Partition[g])
                    if (node >= 0 && node < NodeCount) _groupOf[node] = g;
            for (var i = 0; i < NodeCount; i++)
                if (_groupOf[i] < 0) _groupOf[i] = 0;
        }
        RecomputeRoutes();
    }

    /// <summary>
    /// Routes a point-to-point message along the current shortest path. Dropped messages
    /// report where along the line they stop so the theatre can show the loss in place.
    /// </summary>
    public Delivery Route(int from, int to, double sendT)
    {
        if (from == to) return new Delivery(true, sendT, 0, 0);
        var nominal = PathOrDirect(from, to);
        if (_down[to])
        {
            var arrive = sendT + nominal * Jitter();
            return new Delivery(false, 0, arrive, 1.0);
        }
        if (_down[from] || double.IsInfinity(_distance[from, to]))
        {
            return new Delivery(false, 0, sendT + nominal * 0.5, 0.5);
        }

        var t = sendT;
        var node = from;
        var guard = 0;
        while (node != to && guard++ < NodeCount + 1)
        {
            var next = _nextHop[node, to];
            if (next < 0) return new Delivery(false, 0, t + nominal * 0.5, 0.5);
            t += _linkLatency[Key(node, next)] * LatencyScale * Jitter();
            node = next;
        }
        return new Delivery(true, TraceJson.R(t), 0, 0);
    }

    /// <summary>
    /// Gossip flood from <paramref name="source"/>: each node relays on first receipt, so a
    /// node's arrival time is its shortest jittered path. Returns the first-arrival relay tree.
    /// </summary>
    public List<(int From, int To, double SendT, double ArriveT)> Flood(int source, double startT, Func<int, bool>? relays = null)
    {
        var tree = new List<(int, int, double, double)>();
        if (_down[source]) return tree;

        var arrival = Enumerable.Repeat(Unreachable, NodeCount).ToArray();
        var parent = Enumerable.Repeat(-1, NodeCount).ToArray();
        var done = new bool[NodeCount];
        arrival[source] = startT;
        var queue = new PriorityQueue<int, (double T, int Node)>();
        queue.Enqueue(source, (startT, source));

        while (queue.TryDequeue(out var u, out var priority))
        {
            if (done[u] || priority.T > arrival[u]) continue;
            done[u] = true;
            if (u != source && relays != null && !relays(u)) continue;
            foreach (var v in _adjacency[u])
            {
                if (done[v] || _down[v] || Separated(u, v)) continue;
                var t = arrival[u] + _linkLatency[Key(u, v)] * LatencyScale * Jitter();
                if (t < arrival[v])
                {
                    arrival[v] = t;
                    parent[v] = u;
                    queue.Enqueue(v, (t, v));
                }
            }
        }

        for (var v = 0; v < NodeCount; v++)
        {
            if (v == source || parent[v] < 0) continue;
            tree.Add((parent[v], v, TraceJson.R(arrival[parent[v]]), TraceJson.R(arrival[v])));
        }
        tree.Sort((x, y) => x.Item4 != y.Item4 ? x.Item4.CompareTo(y.Item4) : x.Item2.CompareTo(y.Item2));
        return tree;
    }

    private double Jitter() => _jitter <= 0 ? 1.0 : 1.0 + _jitter * (2 * _jitterRng.NextDouble() - 1);

    private bool Separated(int a, int b) => _groupOf != null && _groupOf[a] != _groupOf[b];

    private double PathOrDirect(int from, int to)
    {
        var d = _distance[from, to];
        if (!double.IsInfinity(d)) return d * LatencyScale;
        return (_linkLatency.TryGetValue(Key(from, to), out var l) ? l : BaseLatencyMs) * LatencyScale;
    }

    private static long Key(int a, int b) => a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;

    private void AddLink(int a, int b, Random rng)
    {
        if (a == b || _linkLatency.ContainsKey(Key(a, b))) return;
        var latency = TraceJson.R(BaseLatencyMs * (0.6 + 0.8 * rng.NextDouble()));
        _linkLatency[Key(a, b)] = latency;
        _adjacency[a].Add(b);
        _adjacency[b].Add(a);
        _links.Add((Math.Min(a, b), Math.Max(a, b), latency));
    }

    private void BuildTopology(Random rng)
    {
        var n = NodeCount;
        switch (Topology)
        {
            case NetworkTopologyType.Ring:
                for (var i = 0; i < n; i++) AddLink(i, (i + 1) % n, rng);
                break;
            case NetworkTopologyType.Star:
                for (var i = 0; i < n - 1; i++) AddLink(n - 1, i, rng);
                break;
            case NetworkTopologyType.Tree:
                for (var i = 1; i < n; i++) AddLink(i, (i - 1) / 2, rng);
                break;
            case NetworkTopologyType.Random:
            {
                var p = Math.Clamp(2.5 * Math.Log(Math.Max(n, 2)) / n, 0.25, 0.9);
                for (var i = 0; i < n; i++)
                for (var j = i + 1; j < n; j++)
                    if (rng.NextDouble() < p) AddLink(i, j, rng);
                break;
            }
            case NetworkTopologyType.SmallWorld:
            {
                var k = Math.Min(2, Math.Max(1, (n - 1) / 2));
                var pending = new List<(int, int)>();
                for (var i = 0; i < n; i++)
                for (var s = 1; s <= k; s++)
                    pending.Add((i, (i + s) % n));
                foreach (var (a, b) in pending)
                {
                    if (rng.NextDouble() < 0.2)
                    {
                        var target = rng.Next(n);
                        if (target != a && !_linkLatency.ContainsKey(Key(a, target))) AddLink(a, target, rng);
                        else AddLink(a, b, rng);
                    }
                    else AddLink(a, b, rng);
                }
                break;
            }
            case NetworkTopologyType.ScaleFree:
            {
                var m = Math.Min(2, n - 1);
                for (var i = 0; i <= m; i++)
                for (var j = i + 1; j <= m; j++)
                    AddLink(i, j, rng);
                for (var v = m + 1; v < n; v++)
                {
                    var targets = new HashSet<int>();
                    while (targets.Count < m)
                    {
                        var totalDegree = 0;
                        for (var u = 0; u < v; u++) totalDegree += _adjacency[u].Count;
                        var pick = rng.Next(Math.Max(totalDegree, 1));
                        for (var u = 0; u < v; u++)
                        {
                            pick -= _adjacency[u].Count;
                            if (pick < 0) { targets.Add(u); break; }
                        }
                        if (totalDegree == 0) targets.Add(rng.Next(v));
                    }
                    foreach (var t in targets.OrderBy(x => x)) AddLink(v, t, rng);
                }
                break;
            }
            case NetworkTopologyType.Grid:
            {
                var cols = (int)Math.Ceiling(Math.Sqrt(n));
                for (var i = 0; i < n; i++)
                {
                    if ((i + 1) % cols != 0 && i + 1 < n) AddLink(i, i + 1, rng);
                    if (i + cols < n) AddLink(i, i + cols, rng);
                }
                break;
            }
            default:
                for (var i = 0; i < n; i++)
                for (var j = i + 1; j < n; j++)
                    AddLink(i, j, rng);
                break;
        }
        foreach (var list in _adjacency) list.Sort();
    }

    private void EnsureConnected(Random rng)
    {
        while (true)
        {
            var component = LabelComponents();
            if (component.All(c => c == 0)) break;
            AddLink(Array.IndexOf(component, 0), Array.IndexOf(component, 1), rng);
        }
        foreach (var list in _adjacency) list.Sort();
    }

    private int[] LabelComponents()
    {
        var component = Enumerable.Repeat(-1, NodeCount).ToArray();
        var next = 0;
        for (var s = 0; s < NodeCount; s++)
        {
            if (component[s] >= 0) continue;
            var stack = new Stack<int>();
            stack.Push(s);
            component[s] = next;
            while (stack.Count > 0)
            {
                var u = stack.Pop();
                foreach (var v in _adjacency[u])
                    if (component[v] < 0) { component[v] = next; stack.Push(v); }
            }
            next++;
        }
        return component;
    }

    private void BuildLayout()
    {
        var n = NodeCount;
        switch (Topology)
        {
            case NetworkTopologyType.Star:
                _positions[n - 1] = (0.5, 0.5);
                for (var i = 0; i < n - 1; i++) _positions[i] = OnCircle(i, n - 1, 0.42);
                break;
            case NetworkTopologyType.Tree:
            {
                var depth = (int)Math.Floor(Math.Log2(n)) + 1;
                for (var i = 0; i < n; i++)
                {
                    var level = (int)Math.Floor(Math.Log2(i + 1));
                    var first = (1 << level) - 1;
                    var width = Math.Min(1 << level, n - first);
                    var x = (i - first + 0.5) / width;
                    var y = depth == 1 ? 0.5 : 0.1 + 0.8 * level / (depth - 1);
                    _positions[i] = (0.06 + 0.88 * x, y);
                }
                break;
            }
            case NetworkTopologyType.Grid:
            {
                var cols = (int)Math.Ceiling(Math.Sqrt(n));
                var rows = (int)Math.Ceiling(n / (double)cols);
                for (var i = 0; i < n; i++)
                {
                    var c = i % cols;
                    var r = i / cols;
                    _positions[i] = (0.1 + 0.8 * (cols == 1 ? 0.5 : c / (double)(cols - 1)),
                                     0.1 + 0.8 * (rows == 1 ? 0.5 : r / (double)(rows - 1)));
                }
                break;
            }
            default:
                for (var i = 0; i < n; i++) _positions[i] = OnCircle(i, n, 0.42);
                break;
        }
    }

    private static (double X, double Y) OnCircle(int i, int count, double radius)
    {
        var angle = -Math.PI / 2 + 2 * Math.PI * i / Math.Max(count, 1);
        return (Math.Round(0.5 + radius * Math.Cos(angle), 4), Math.Round(0.5 + radius * Math.Sin(angle), 4));
    }

    private void RecomputeRoutes()
    {
        var n = NodeCount;
        _distance = new double[n, n];
        _nextHop = new int[n, n];
        for (var i = 0; i < n; i++)
        for (var j = 0; j < n; j++)
        {
            _distance[i, j] = i == j ? 0 : Unreachable;
            _nextHop[i, j] = -1;
        }

        foreach (var (a, b, latency) in _links)
        {
            if (Separated(a, b)) continue;
            _distance[a, b] = latency;
            _distance[b, a] = latency;
            _nextHop[a, b] = b;
            _nextHop[b, a] = a;
        }

        for (var k = 0; k < n; k++)
        {
            if (_down[k]) continue;
            for (var i = 0; i < n; i++)
            {
                if (double.IsInfinity(_distance[i, k])) continue;
                for (var j = 0; j < n; j++)
                {
                    var through = _distance[i, k] + _distance[k, j];
                    if (through < _distance[i, j])
                    {
                        _distance[i, j] = through;
                        _nextHop[i, j] = _nextHop[i, k];
                    }
                }
            }
        }
    }
}
