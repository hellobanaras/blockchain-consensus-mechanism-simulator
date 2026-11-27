using Consensus.Core.Enums;
using Consensus.Core.Interfaces;
using Consensus.Core.Simulation.Chain;
using Consensus.Core.Simulation.Engine;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Core.Protocols;

/// <summary>
/// Proof of Elapsed Time as in Hyperledger Sawtooth PoET 1.0, with the trusted timer
/// modelled rather than run in SGX. Every validator draws a wait from an exponential
/// distribution with mean (target interval × active validators), sleeps, and claims the
/// block if its timer expires first. Validators restart their timer whenever they adopt
/// a new head. A Byzantine "fastTimer" validator has a compromised enclave that shortens
/// its waits; Sawtooth's z-test flags validators that win far more often than chance.
/// </summary>
public sealed class PoetProtocol : IConsensusProtocol
{
    private double[] _timerEnd = [];
    private readonly HashSet<int> _flagged = new();
    private int _falseFlags;

    public ConsensusAlgorithm Algorithm => ConsensusAlgorithm.ProofOfElapsedTime;
    public string Name => "Proof of Elapsed Time";
    public string ShortName => "PoET";
    public int MinimumNodes => 3;
    public bool ProbabilisticFinality => true;
    public string DefaultByzantineBehavior => "fastTimer";
    public IReadOnlyList<string> ByzantineBehaviors { get; } = ["fastTimer", "silent"];

    public IReadOnlyList<PolicyDescriptor> PolicyDefaults(EngineContext ctx) =>
    [
        new PolicyDescriptor
        {
            Key = "targetBlockTimeMs", Label = "Target block interval", Min = 200, Max = 600000, Step = 100,
            Value = ctx.Config.BlockTimeMs, Unit = "ms",
            Help = "Expected time until the shortest of all timers expires."
        },
        new PolicyDescriptor
        {
            Key = "cheatFactor", Label = "Compromised timer multiplier", Min = 0.02, Max = 1, Step = 0.01, Value = 0.15,
            Help = "A cheating validator's waits are this fraction of an honest wait, so it wins far more often."
        },
        new PolicyDescriptor
        {
            Key = "zMax", Label = "z-test threshold", Min = 1, Max = 6, Step = 0.025, Value = 3.5,
            Help = "How many standard deviations above its fair share a validator may win (Sawtooth's ztest_maximum_win_deviation). " +
                   "Sawtooth ships 3.075, which over a 50-block window falsely flags an honest validator in about one 100-round run in eight; 3.5 keeps detection inside 30 rounds with fewer false alarms."
        },
        new PolicyDescriptor
        {
            Key = "zMinWins", Label = "z-test minimum wins", Min = 1, Max = 20, Step = 1, Value = 3,
            Help = "Sawtooth's ztest_minimum_win_count: the test only runs after a validator has won this many blocks."
        },
        new PolicyDescriptor
        {
            Key = "zMinBlocks", Label = "z-test minimum sample", Min = 5, Max = 200, Step = 1, Value = 20,
            Help = "Blocks observed before the test runs. On small samples the normal approximation flags honest validators."
        },
        new PolicyDescriptor
        {
            Key = "zWindow", Label = "z-test window", Min = 5, Max = 500, Step = 1, Value = 50, Unit = "blocks",
            Help = "How many recent blocks the z-test looks at."
        },
        new PolicyDescriptor
        {
            Key = "confirmations", Label = "Confirmations", Min = 1, Max = 12, Step = 1, Value = 2, Unit = "blocks",
            Help = "PoET forks like proof of work; a block counts as settled after this many blocks on top."
        }
    ];

    public void Initialize(EngineContext ctx)
    {
        _timerEnd = Enumerable.Repeat(double.NaN, ctx.N).ToArray();
        _flagged.Clear();
        _falseFlags = 0;
    }

    private bool Participates(EngineContext ctx, int i) =>
        ctx.Up(i) && ctx.Behavior(i) != "silent" && !_flagged.Contains(i);

    private int ActiveCount(EngineContext ctx) => Math.Max(1, Enumerable.Range(0, ctx.N).Count(i => Participates(ctx, i)));

    private void StartTimer(EngineContext ctx, int i, double t)
    {
        var mean = ctx.P("targetBlockTimeMs") * ActiveCount(ctx);
        if (ctx.Behavior(i) == "fastTimer") mean *= ctx.P("cheatFactor");
        var wait = TraceJson.R(Math.Max(1, ctx.Exponential(mean)));
        _timerEnd[i] = TraceJson.R(t + wait);
        ctx.Trace.Emit(TraceKind.TimerStart, t, i, data: new Dictionary<string, object> { ["ms"] = wait });
    }

    public void PlanRound(EngineContext ctx)
    {
        var t0 = ctx.Now;
        var target = ctx.P("targetBlockTimeMs");
        var deadline = t0 + 25 * target;
        var deliveries = new PriorityQueue<(int Node, string Hash), (double T, long Seq)>();
        long seq = 0;
        SimBlock? first = null;
        var now = t0;

        for (var i = 0; i < ctx.N; i++)
        {
            if (!Participates(ctx, i)) { _timerEnd[i] = double.NaN; continue; }
            if (double.IsNaN(_timerEnd[i]) || _timerEnd[i] < t0) StartTimer(ctx, i, t0);
        }
        var forkWindow = Math.Max(ctx.Network.Diameter() * 1.5, 1);

        while (true)
        {
            if (first != null && deliveries.Count == 0) break;

            var winner = -1;
            var fireT = double.PositiveInfinity;
            for (var i = 0; i < ctx.N; i++)
            {
                if (!Participates(ctx, i) || double.IsNaN(_timerEnd[i]) || _timerEnd[i] >= fireT) continue;
                fireT = _timerEnd[i];
                winner = i;
            }
            if (first != null && fireT > first.T + forkWindow) fireT = double.PositiveInfinity;
            var deliverT = deliveries.TryPeek(out _, out var p) ? p.T : double.PositiveInfinity;
            var t = Math.Min(fireT, deliverT);
            if (double.IsInfinity(t) || t > deadline) break;
            now = t;

            if (deliverT <= fireT)
            {
                var (node, hash) = deliveries.Dequeue();
                var block = ctx.Chain.Get(hash)!;
                if (!ctx.Up(node) || block.Proposer is { } by && _flagged.Contains(by)) continue;
                if (ctx.OfferBlock(node, block))
                {
                    ctx.Trace.Emit(TraceKind.BlockAccepted, t, node, block: block.Short,
                        data: new Dictionary<string, object> { ["h"] = block.Height });
                    if (Participates(ctx, node)) StartTimer(ctx, node, t);
                }
                continue;
            }

            ctx.Trace.Emit(TraceKind.TimerFire, fireT, winner);
            var parent = ctx.Chain.LocalHead(winner);
            if (FailsZTest(ctx, winner, parent, fireT)) continue;
            var mined = ctx.Chain.Add(ctx.NewBlock(parent, winner, fireT));
            ctx.OfferBlock(winner, mined);
            ctx.Nodes[winner].BlocksProduced++;
            ctx.Outcome.BlocksProduced++;
            first ??= mined;
            ctx.Trace.Emit(TraceKind.BlockFound, fireT, winner, block: mined.Short, data: new Dictionary<string, object>
            {
                ["h"] = mined.Height,
                ["parent"] = parent.Short,
                ["certificate"] = mined.Hash[..16]
            });
            if (ctx.Chain.HasSibling(mined))
            {
                ctx.Trace.Emit(TraceKind.Fork, fireT, winner, block: mined.Short,
                    data: new Dictionary<string, object> { ["h"] = mined.Height, ["parent"] = parent.Short });
            }
            StartTimer(ctx, winner, fireT);
            foreach (var edge in ctx.Gossip(winner, fireT, "block", mined.Short, node => ctx.Behavior(node) != "silent"))
                deliveries.Enqueue((edge.To, mined.Hash), (edge.ArriveT, seq++));
        }

        var end = Math.Max(now, t0 + 1);
        ctx.ResolveLongestChain(end);
        Settle(ctx, end);

        ctx.Outcome.Success = first != null;
        ctx.Outcome.Leader = first?.Proposer;
        ctx.Outcome.Block = ctx.Chain.Head.Short;
        ctx.Outcome.CommitLatencyMs = first != null ? TraceJson.R(end - first.T) : 0;
        if (first == null) ctx.Outcome.Reason = "No validator's timer expired before the round deadline";
        ctx.RoundEnd = end;
    }

    private static void Settle(EngineContext ctx, double t)
    {
        var confirmations = (int)ctx.P("confirmations");
        var depthTarget = ctx.Chain.Head.Height - confirmations + 1;
        if (depthTarget <= 0) return;
        var settled = ctx.Chain.PathToGenesis(ctx.Chain.Head.Hash).FirstOrDefault(b => b.Height == depthTarget);
        if (settled == null) return;
        foreach (var block in ctx.Chain.FinalizeUpTo(settled.Hash, t))
        {
            ctx.Trace.Emit(TraceKind.Finalized, t, block.Proposer, block: block.Short, data: new Dictionary<string, object>
            {
                ["h"] = block.Height,
                ["rule"] = $"{confirmations} confirmations",
                ["probabilistic"] = true
            });
        }
    }

    /// <summary>
    /// Sawtooth runs the z-test when a validator claims a block: counting this claim, over the
    /// last <c>zWindow</c> blocks of the chain it extends, z = (wins − ½ − N·p) / √(N·p·(1−p))
    /// with p = 1 / active validators and a continuity correction. A failing claim is rejected
    /// and the validator is excluded from then on.
    /// </summary>
    private bool FailsZTest(EngineContext ctx, int node, SimBlock parent, double t)
    {
        var window = (int)ctx.P("zWindow");
        var recent = ctx.Chain.PathToGenesis(parent.Hash).Where(b => b.Height > 0).Take(window - 1).ToList();
        var observed = recent.Count + 1;
        var wins = recent.Count(b => b.Proposer == node) + 1;
        if (observed < Math.Min((int)ctx.P("zMinBlocks"), window) || wins < (int)ctx.P("zMinWins")) return false;
        var p = 1.0 / ActiveCount(ctx);
        var sd = Math.Sqrt(observed * p * (1 - p));
        var z = sd > 0 ? (wins - 0.5 - observed * p) / sd : 0;
        if (z <= ctx.P("zMax")) return false;

        _flagged.Add(node);
        ctx.Nodes[node].Flagged = true;
        _timerEnd[node] = double.NaN;
        if (ctx.Honest(node)) _falseFlags++;
        else ctx.Metrics.CheaterFlaggedRound ??= ctx.Round;
        ctx.Trace.Emit(TraceKind.Flagged, t, node, data: new Dictionary<string, object>
        {
            ["z"] = Math.Round(z, 3),
            ["wins"] = wins,
            ["expected"] = Math.Round(observed * p, 2),
            ["window"] = observed,
            ["zMax"] = ctx.P("zMax"),
            ["rejected"] = true
        });
        return true;
    }

    public Dictionary<string, object> Snapshot(EngineContext ctx) => new()
    {
        ["timers"] = _timerEnd.Select(x => double.IsNaN(x) ? -1 : x).ToArray(),
        ["flagged"] = _flagged.OrderBy(x => x).ToArray(),
        ["active"] = ActiveCount(ctx)
    };

    public Dictionary<string, object> HeaderInfo(EngineContext ctx) => new()
    {
        ["rule"] = "Shortest wait wins; validators restart their timer on every new head",
        ["waitMean"] = "target × active validators",
        ["zMax"] = ctx.P("zMax")
    };

    public Dictionary<string, object> GetMetrics(EngineContext ctx)
    {
        var cheaters = ctx.Nodes.Where(n => n.Byzantine && n.Behavior == "fastTimer").Select(n => n.Index).ToList();
        var canonical = ctx.Chain.PathToGenesis(ctx.Chain.Head.Hash).Where(b => b.Height > 0).ToList();
        var cheaterShare = canonical.Count > 0
            ? (double)canonical.Count(b => b.Proposer is { } p && cheaters.Contains(p)) / canonical.Count
            : 0;
        return new Dictionary<string, object>
        {
            ["flagged"] = _flagged.Count,
            ["falseFlags"] = _falseFlags,
            ["cheaterBlockShare"] = Math.Round(cheaterShare, 4),
            ["nakamoto"] = Analytics.FairnessMetrics.NakamotoCoefficient(
                Enumerable.Range(0, ctx.N).Select(i => (double)canonical.Count(b => b.Proposer == i)), 0.5)
        };
    }

    public int? CurrentLeader(EngineContext ctx)
    {
        var best = -1;
        for (var i = 0; i < ctx.N; i++)
        {
            if (!Participates(ctx, i) || double.IsNaN(_timerEnd[i])) continue;
            if (best < 0 || _timerEnd[i] < _timerEnd[best]) best = i;
        }
        return best >= 0 ? best : null;
    }
}
