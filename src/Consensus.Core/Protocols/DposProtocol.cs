using Consensus.Core.Analytics;
using Consensus.Core.Enums;
using Consensus.Core.Interfaces;
using Consensus.Core.Simulation.Chain;
using Consensus.Core.Simulation.Engine;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Core.Protocols;

/// <summary>
/// Delegated proof of stake in the style of BitShares / EOSIO. Stakeholders cast
/// stake-weighted approval votes, and the top K candidates become block producers.
/// Producers take turns in a shuffled schedule; a producer that misses its turn leaves an
/// empty slot. A block becomes irreversible once ⌊2K/3⌋+1 distinct producers have built
/// on it. Elections run periodically, and voters stop backing producers that miss slots
/// or double-sign.
/// </summary>
public sealed class DposProtocol : IConsensusProtocol
{
    private List<int> _witnesses = new();
    private List<int> _schedule = new();
    private int _turn;
    private double[] _reliability = [];
    private double[][] _affinity = [];
    private long _lastElection;
    private readonly Dictionary<int, double> _tally = new();
    private int _elections;

    public ConsensusAlgorithm Algorithm => ConsensusAlgorithm.DelegatedProofOfStake;
    public string Name => "Delegated Proof of Stake";
    public string ShortName => "DPoS";
    public int MinimumNodes => 3;
    public bool ProbabilisticFinality => false;
    public string DefaultByzantineBehavior => "skip";
    public IReadOnlyList<string> ByzantineBehaviors { get; } = ["skip", "doubleSign"];

    public static int DefaultWitnessCount(int n) => Math.Max(3, Math.Min(21, n / 2));

    public IReadOnlyList<PolicyDescriptor> PolicyDefaults(EngineContext ctx)
    {
        var k = Math.Min(DefaultWitnessCount(ctx.N), ctx.N);
        return
        [
            new PolicyDescriptor
            {
                Key = "witnessCount", Label = "Elected producers (K)", Min = 1, Max = Math.Min(21, ctx.N), Step = 1, Value = k,
                Help = "How many top-voted candidates produce blocks. EOS uses 21."
            },
            new PolicyDescriptor
            {
                Key = "slotMs", Label = "Slot length", Min = 200, Max = 60000, Step = 100, Value = ctx.Config.BlockTimeMs, Unit = "ms",
                Help = "Each producer gets one slot per schedule round. EOS uses 500 ms."
            },
            new PolicyDescriptor
            {
                Key = "electionInterval", Label = "Election every", Min = 1, Max = 500, Step = 1, Value = 2 * k, Unit = "slots",
                Help = "Votes are re-tallied this often and the producer set may change."
            },
            new PolicyDescriptor
            {
                Key = "votesPerVoter", Label = "Approvals per voter", Min = 1, Max = Math.Min(30, ctx.N), Step = 1, Value = Math.Min(3, k),
                Help = "Each stakeholder approves up to this many candidates, each with its full stake."
            },
            new PolicyDescriptor
            {
                Key = "missPenalty", Label = "Voter reaction to a missed slot", Min = 0.05, Max = 1, Step = 0.05, Value = 0.5,
                Help = "How sharply voters lose trust in a producer each time it misses a slot (exponential moving average)."
            }
        ];
    }

    public void Initialize(EngineContext ctx)
    {
        _reliability = Enumerable.Repeat(1.0, ctx.N).ToArray();
        _affinity = new double[ctx.N][];
        for (var v = 0; v < ctx.N; v++)
        {
            _affinity[v] = new double[ctx.N];
            for (var c = 0; c < ctx.N; c++) _affinity[v][c] = c == v ? 2.0 : 0.5 + ctx.Rng.NextDouble();
        }
        _witnesses.Clear();
        _schedule.Clear();
        _turn = 0;
        _lastElection = 0;
        _elections = 0;
    }

    private int K(EngineContext ctx) => Math.Clamp((int)ctx.P("witnessCount"), 1, ctx.N);

    private int LibThreshold(EngineContext ctx) => 2 * Math.Min(K(ctx), _witnesses.Count) / 3 + 1;

    public void PlanRound(EngineContext ctx)
    {
        var t0 = ctx.Now;
        var slotMs = ctx.P("slotMs");
        var produceT = t0 + 2;

        if (_witnesses.Count == 0 || (_turn == 0 && ctx.Round - _lastElection >= ctx.P("electionInterval")))
        {
            RunElection(ctx, t0);
            produceT = t0 + Math.Max(2, Math.Min(slotMs / 4, ctx.Network.Diameter() + 2));
        }
        if (_turn == 0 || _schedule.Count == 0) Reshuffle(ctx);

        var producer = _schedule[_turn % _schedule.Count];
        var turn = _turn;
        _turn = (_turn + 1) % _schedule.Count;

        ctx.Trace.Emit(TraceKind.LeaderElected, t0, producer, data: new Dictionary<string, object>
        {
            ["turn"] = turn,
            ["of"] = _schedule.Count,
            ["schedule"] = _schedule.ToArray()
        });

        var penalty = ctx.P("missPenalty");
        SimBlock? produced = null;
        var reachedAll = produceT;
        if (!ctx.Up(producer) || ctx.Behavior(producer) == "skip")
        {
            _reliability[producer] *= 1 - penalty;
            ctx.Metrics.SlotsMissed++;
            ctx.Nodes[producer].MissedSlots++;
            ctx.Trace.Emit(TraceKind.SlotMissed, t0 + slotMs / 2, producer, data: new Dictionary<string, object>
            {
                ["turn"] = turn,
                ["reliability"] = Math.Round(_reliability[producer], 3)
            });
            ctx.Outcome.Reason = ctx.Up(producer) ? "Producer skipped its slot" : "Producer is offline: empty slot";
        }
        else
        {
            var parent = ctx.Chain.LocalHead(producer);
            produced = ctx.Chain.Add(ctx.NewBlock(parent, producer, produceT, salt: $"slot{ctx.Round}"));
            ctx.OfferBlock(producer, produced);
            ctx.Nodes[producer].BlocksProduced++;
            ctx.Trace.Emit(TraceKind.BlockFound, produceT, producer, block: produced.Short, data: new Dictionary<string, object>
            {
                ["h"] = produced.Height,
                ["parent"] = parent.Short,
                ["turn"] = turn
            });

            if (ctx.Behavior(producer) == "doubleSign")
            {
                var rival = ctx.Chain.Add(ctx.NewBlock(parent, producer, produceT, salt: $"slot{ctx.Round}b"));
                _reliability[producer] = 0;
                ctx.Metrics.Equivocations++;
                ctx.Trace.Emit(TraceKind.Equivocation, produceT, producer, data: new Dictionary<string, object>
                {
                    ["blocks"] = new[] { produced.Short, rival.Short },
                    ["evidence"] = "two signed blocks for one slot"
                });
                reachedAll = Broadcast(ctx, producer, produced, produceT, half: 0);
                Broadcast(ctx, producer, rival, produceT, half: 1);
            }
            else
            {
                _reliability[producer] = _reliability[producer] * (1 - penalty) + penalty;
                reachedAll = Broadcast(ctx, producer, produced, produceT, half: -1);
            }
            ctx.Outcome.BlocksProduced = 1;
        }

        var end = t0 + slotMs;
        var lib = ctx.Chain.LastFinal();
        ctx.ResolveLongestChain(end - 2, lib);
        AdvanceLib(ctx, end - 1);

        ctx.Outcome.Success = produced != null && ctx.Chain.Get(produced.Hash)?.Canonical == true;
        ctx.Outcome.Leader = producer;
        ctx.Outcome.Block = produced?.Short;
        if (produced != null && !ctx.Outcome.Success) ctx.Outcome.Reason ??= "Block lost the fork choice";
        if (ctx.Outcome.Success) ctx.Outcome.CommitLatencyMs = TraceJson.R(reachedAll - t0);
        ctx.RoundEnd = end;
    }

    private static double Broadcast(EngineContext ctx, int producer, SimBlock block, double t, int half)
    {
        var last = t;
        if (half < 0)
        {
            foreach (var edge in ctx.Gossip(producer, t, "block", block.Short, ctx.Up))
            {
                if (!ctx.OfferBlock(edge.To, block)) continue;
                last = Math.Max(last, edge.ArriveT);
                ctx.Trace.Emit(TraceKind.BlockAccepted, edge.ArriveT, edge.To, block: block.Short,
                    data: new Dictionary<string, object> { ["h"] = block.Height });
            }
            return last;
        }

        var k = 0;
        for (var j = 0; j < ctx.N; j++)
        {
            if (j == producer) continue;
            if (k++ % 2 != half) continue;
            var d = ctx.Send(producer, j, t, "block", block.Short);
            if (!d.Delivered || !ctx.OfferBlock(j, block)) continue;
            last = Math.Max(last, d.ArriveT);
            ctx.Trace.Emit(TraceKind.BlockAccepted, d.ArriveT, j, block: block.Short,
                data: new Dictionary<string, object> { ["h"] = block.Height });
        }
        return last;
    }

    private void RunElection(EngineContext ctx, double t)
    {
        var k = K(ctx);
        var approvals = Math.Clamp((int)ctx.P("votesPerVoter"), 1, ctx.N);
        _tally.Clear();
        for (var c = 0; c < ctx.N; c++) _tally[c] = 0;

        for (var v = 0; v < ctx.N; v++)
        {
            if (!ctx.Up(v)) continue;
            var voter = v;
            var choices = Enumerable.Range(0, ctx.N)
                .OrderByDescending(c => _affinity[voter][c] * _reliability[c])
                .ThenBy(c => c)
                .Take(approvals)
                .ToList();
            foreach (var c in choices)
            {
                _tally[c] += ctx.Nodes[v].Stake;
                if (c != v) ctx.Send(v, c, t, "vote", data: new Dictionary<string, object> { ["stake"] = Math.Round(ctx.Nodes[v].Stake, 2) });
            }
        }

        var previous = _witnesses.ToHashSet();
        _witnesses = _tally.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).Take(k).Select(kv => kv.Key).OrderBy(x => x).ToList();
        var added = _witnesses.Where(w => !previous.Contains(w)).ToArray();
        var removed = previous.Where(w => !_witnesses.Contains(w)).OrderBy(x => x).ToArray();
        _lastElection = ctx.Round;
        _elections++;
        ctx.Metrics.Elections++;
        if (removed.Any(r => !ctx.Honest(r) || ctx.Nodes[r].MissedSlots > 0))
            ctx.Metrics.FaultyWitnessRemovedRound ??= ctx.Round;

        ctx.Trace.Emit(TraceKind.Election, t + Math.Max(1, ctx.Network.Diameter()), data: new Dictionary<string, object>
        {
            ["witnesses"] = _witnesses.ToArray(),
            ["added"] = added,
            ["removed"] = removed,
            ["tally"] = Enumerable.Range(0, ctx.N).Select(c => Math.Round(_tally[c], 1)).ToArray()
        });
    }

    private void Reshuffle(EngineContext ctx)
    {
        _schedule = _witnesses.ToList();
        for (var i = _schedule.Count - 1; i > 0; i--)
        {
            var j = ctx.Rng.Next(i + 1);
            (_schedule[i], _schedule[j]) = (_schedule[j], _schedule[i]);
        }
        _turn = 0;
    }

    private void AdvanceLib(EngineContext ctx, double t)
    {
        var need = LibThreshold(ctx);
        var producers = new HashSet<int>();
        foreach (var block in ctx.Chain.PathToGenesis(ctx.Chain.Head.Hash))
        {
            if (block.Height == 0 || block.Final) return;
            if (block.Proposer is { } p) producers.Add(p);
            if (producers.Count < need) continue;

            foreach (var final in ctx.Chain.FinalizeUpTo(block.Hash, t))
            {
                ctx.Trace.Emit(TraceKind.Finalized, t, final.Proposer, block: final.Short, data: new Dictionary<string, object>
                {
                    ["h"] = final.Height,
                    ["rule"] = $"⌊2K/3⌋+1 = {need} distinct producers built on it"
                });
            }
            return;
        }
    }

    public Dictionary<string, object> Snapshot(EngineContext ctx) => new()
    {
        ["witnesses"] = _witnesses.ToArray(),
        ["schedule"] = _schedule.ToArray(),
        ["turn"] = _turn,
        ["reliability"] = _reliability.Select(r => Math.Round(r, 3)).ToArray(),
        ["tally"] = Enumerable.Range(0, ctx.N).Select(c => Math.Round(_tally.GetValueOrDefault(c), 1)).ToArray(),
        ["lib"] = ctx.Chain.LastFinal()?.Height ?? 0
    };

    public Dictionary<string, object> HeaderInfo(EngineContext ctx) => new()
    {
        ["k"] = K(ctx),
        ["rule"] = "Top-K voted producers take turns; ⌊2K/3⌋+1 distinct producers make a block irreversible",
        ["libThreshold"] = 2 * K(ctx) / 3 + 1
    };

    public Dictionary<string, object> GetMetrics(EngineContext ctx) => new()
    {
        ["witnessCount"] = _witnesses.Count,
        ["elections"] = _elections,
        ["nakamoto"] = FairnessMetrics.NakamotoCoefficient(_witnesses.Select(w => _tally.GetValueOrDefault(w)), 1.0 / 3),
        ["stakeGini"] = Math.Round(FairnessMetrics.ComputeGini(ctx.Nodes.Select(n => (int)Math.Round(n.Stake))), 4)
    };

    public int? CurrentLeader(EngineContext ctx) =>
        _schedule.Count > 0 ? _schedule[_turn % _schedule.Count] : null;
}
