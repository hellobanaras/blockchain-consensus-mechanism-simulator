using Consensus.Core.Analytics;
using Consensus.Core.Enums;
using Consensus.Core.Interfaces;
using Consensus.Core.Simulation.Chain;
using Consensus.Core.Simulation.Engine;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Core.Protocols;

/// <summary>
/// Nakamoto proof of work. Each miner finds blocks as a Poisson process with rate
/// proportional to its hash power; blocks gossip hop by hop, so two miners can find
/// competing blocks before either hears of the other (a fork). Nodes follow the
/// longest chain they have seen, ties keep the first seen. A block is settled after
/// k confirmations. A Byzantine "privateChain" miner runs the double-spend race from
/// Nakamoto's whitepaper §11: mine in secret, publish once longer than an honest
/// chain that is already k deep.
/// </summary>
public sealed class PowProtocol : IConsensusProtocol
{
    private const double JoulesPerTerahash = 30;

    private double[] _nextFind = [];
    private double _difficulty;
    private double _initialDifficulty;
    private long _lastRetargetHeight;
    private int _retargets;
    private SimBlock? _privateTip;
    private SimBlock? _attackBase;
    private (string Tip, int HonestDepth, int Attacker)? _release;
    private int _doubleSpends;
    private int _attackAttempts;
    private int _attackAbandoned;
    private double _energyJoules;

    public ConsensusAlgorithm Algorithm => ConsensusAlgorithm.ProofOfWork;
    public string Name => "Proof of Work";
    public string ShortName => "PoW";
    public int MinimumNodes => 3;
    public bool ProbabilisticFinality => true;
    public string DefaultByzantineBehavior => "privateChain";
    public IReadOnlyList<string> ByzantineBehaviors { get; } = ["privateChain"];

    public IReadOnlyList<PolicyDescriptor> PolicyDefaults(EngineContext ctx) =>
    [
        new PolicyDescriptor
        {
            Key = "targetBlockTimeMs", Label = "Target block interval", Min = 200, Max = 600000, Step = 100,
            Value = ctx.Config.BlockTimeMs, Unit = "ms",
            Help = "Average time between blocks the difficulty aims for. Short intervals relative to network delay cause more forks."
        },
        new PolicyDescriptor
        {
            Key = "difficultyZeros", Label = "Puzzle difficulty", Min = 1, Max = 5, Step = 1, Value = 3, Unit = "hex zeros",
            Help = "How many leading zeros a block hash needs. Every extra zero is 16× more hashing for the nonce search shown on stage."
        },
        new PolicyDescriptor
        {
            Key = "retargetWindow", Label = "Retarget window", Min = 0, Max = 100, Step = 1, Value = 10, Unit = "blocks",
            Help = "Difficulty is re-tuned every this many blocks so the interval returns to target. 0 disables retargeting."
        },
        new PolicyDescriptor
        {
            Key = "confirmations", Label = "Confirmations", Min = 1, Max = 12, Step = 1, Value = 3, Unit = "blocks",
            Help = "Blocks needed on top before a payment counts as settled. Also how deep the attacker must out-mine."
        },
        new PolicyDescriptor
        {
            Key = "attackerGiveUp", Label = "Attacker gives up when behind by", Min = 1, Max = 20, Step = 1, Value = 6, Unit = "blocks",
            Help = "The private-chain attacker abandons its secret chain once the honest chain leads by this much."
        }
    ];

    public void Initialize(EngineContext ctx)
    {
        var totalPower = ctx.Nodes.Sum(n => n.Power);
        _difficulty = ctx.P("targetBlockTimeMs") * totalPower;
        _initialDifficulty = _difficulty;
        _nextFind = new double[ctx.N];
        for (var i = 0; i < ctx.N; i++) _nextFind[i] = SampleFind(ctx, i, 0);
    }

    public void PlanRound(EngineContext ctx)
    {
        var t0 = ctx.Now;
        var target = ctx.P("targetBlockTimeMs");
        var zeros = (int)ctx.P("difficultyZeros");
        var deadline = t0 + 25 * target;
        var deliveries = new PriorityQueue<(int Node, string Hash), (double T, long Seq)>();
        long seq = 0;
        var publicFound = false;
        var firstPublic = (SimBlock?)null;
        var publicAt = 0.0;
        var now = t0;

        for (var i = 0; i < ctx.N; i++)
            if (_nextFind[i] < t0) _nextFind[i] = SampleFind(ctx, i, t0);
        var forkWindow = Math.Max(ctx.Network.Diameter() * 1.5, 1);

        void MarkPublic(SimBlock block, double at)
        {
            if (firstPublic != null) return;
            firstPublic = block;
            publicAt = at;
        }

        while (true)
        {
            if (publicFound && deliveries.Count == 0) break;

            var miner = -1;
            var findT = double.PositiveInfinity;
            for (var i = 0; i < ctx.N; i++)
            {
                if (!ctx.Up(i) || _nextFind[i] >= findT) continue;
                findT = _nextFind[i];
                miner = i;
            }
            if (firstPublic != null && findT > publicAt + forkWindow) findT = double.PositiveInfinity;
            var deliverT = deliveries.TryPeek(out _, out var p) ? p.T : double.PositiveInfinity;
            var t = Math.Min(findT, deliverT);
            if (double.IsInfinity(t) || t > deadline) break;
            now = t;

            if (deliverT <= findT)
            {
                var (node, hash) = deliveries.Dequeue();
                var block = ctx.Chain.Get(hash)!;
                if (ctx.Up(node) && ctx.Honest(node) && ctx.OfferBlock(node, block))
                {
                    ctx.Trace.Emit(TraceKind.BlockAccepted, t, node, block: block.Short,
                        data: new Dictionary<string, object> { ["h"] = block.Height });
                }
                if (_privateTip != null && CheckRelease(ctx, t, deliveries, ref seq, ref publicFound) is { } released)
                    MarkPublic(released, t);
                continue;
            }

            _nextFind[miner] = SampleFind(ctx, miner, findT);
            if (ctx.Behavior(miner) == "privateChain")
            {
                MinePrivate(ctx, miner, findT, zeros);
                if (CheckRelease(ctx, findT, deliveries, ref seq, ref publicFound) is { } released) MarkPublic(released, findT);
                continue;
            }

            var parent = ctx.Chain.LocalHead(miner);
            var mined = ctx.Chain.Add(ctx.NewBlock(parent, miner, findT, zeros));
            ctx.OfferBlock(miner, mined);
            ctx.Nodes[miner].BlocksProduced++;
            ctx.Outcome.BlocksProduced++;
            MarkPublic(mined, findT);
            publicFound = true;
            ctx.Trace.Emit(TraceKind.BlockFound, findT, miner, block: mined.Short, data: new Dictionary<string, object>
            {
                ["h"] = mined.Height,
                ["parent"] = parent.Short,
                ["nonce"] = mined.Nonce,
                ["hash"] = mined.Hash[..16],
                ["zeros"] = zeros
            });
            if (ctx.Chain.HasSibling(mined))
            {
                ctx.Trace.Emit(TraceKind.Fork, findT, miner, block: mined.Short,
                    data: new Dictionary<string, object> { ["h"] = mined.Height, ["parent"] = parent.Short });
            }
            foreach (var edge in ctx.Gossip(miner, findT, "block", mined.Short, RelaysBlocks(ctx)))
                deliveries.Enqueue((edge.To, mined.Hash), (edge.ArriveT, seq++));
        }

        var end = Math.Max(now, t0 + 1);
        _energyJoules += Enumerable.Range(0, ctx.N).Where(ctx.Up).Sum(i => ctx.Nodes[i].Power)
                         * JoulesPerTerahash * (end - t0) / 1000.0;
        ctx.Metrics.WorkHashes += Enumerable.Range(0, ctx.N).Where(ctx.Up).Sum(i => ctx.Nodes[i].Power)
                                  * 1e12 * (end - t0) / 1000.0;

        ctx.ResolveLongestChain(end);
        if (_release is { } release)
        {
            _release = null;
            if (ctx.Chain.IsAncestor(release.Tip, ctx.Chain.Head.Hash))
            {
                _doubleSpends++;
                ctx.Note(end, $"Double spend: the attacker's chain replaced {release.HonestDepth} honest block(s) that already had {(int)ctx.P("confirmations")} confirmation(s)", release.Attacker);
            }
        }
        Settle(ctx, end);
        Retarget(ctx, end, target);

        ctx.Outcome.Success = firstPublic != null;
        ctx.Outcome.Leader = firstPublic?.Proposer;
        ctx.Outcome.Block = ctx.Chain.Head.Short;
        ctx.Outcome.CommitLatencyMs = firstPublic != null ? TraceJson.R(end - publicAt) : 0;
        if (firstPublic == null)
        {
            ctx.Outcome.Reason = Enumerable.Range(0, ctx.N).Any(i => ctx.Up(i) && ctx.Honest(i))
                ? "No honest block found before the round deadline"
                : "Every honest miner is offline";
        }
        ctx.RoundEnd = end;
    }

    private static Func<int, bool> RelaysBlocks(EngineContext ctx) => node => ctx.Behavior(node) != "privateChain";

    private double SampleFind(EngineContext ctx, int miner, double from)
    {
        var power = Math.Max(ctx.Nodes[miner].Power, 1e-6);
        return TraceJson.R(from + ctx.Exponential(_difficulty / power));
    }

    private void MinePrivate(EngineContext ctx, int miner, double t, int zeros)
    {
        if (_privateTip == null)
        {
            _attackBase = ctx.Chain.Head;
            _privateTip = _attackBase;
            _attackAttempts++;
        }
        var block = ctx.NewBlock(_privateTip, miner, t, zeros, salt: "private");
        block.Private = true;
        ctx.Chain.Add(block);
        _privateTip = block;
        ctx.Nodes[miner].BlocksProduced++;
        ctx.Trace.Emit(TraceKind.BlockFound, t, miner, block: block.Short, data: new Dictionary<string, object>
        {
            ["h"] = block.Height,
            ["parent"] = block.Parent![..8],
            ["private"] = true,
            ["nonce"] = block.Nonce,
            ["hash"] = block.Hash[..16],
            ["lead"] = block.Height - PublicTipHeight(ctx)
        });
    }

    private static long PublicTipHeight(EngineContext ctx) =>
        Enumerable.Range(0, ctx.N).Where(i => ctx.Honest(i)).Select(i => ctx.Chain.LocalHead(i).Height)
            .DefaultIfEmpty(ctx.Chain.Head.Height).Max();

    private SimBlock? CheckRelease(EngineContext ctx, double t,
        PriorityQueue<(int Node, string Hash), (double T, long Seq)> deliveries, ref long seq, ref bool publicFound)
    {
        if (_privateTip == null || _attackBase == null) return null;
        var publicHeight = PublicTipHeight(ctx);
        var confirmations = (int)ctx.P("confirmations");
        var honestDepth = publicHeight - _attackBase.Height;
        var lead = _privateTip.Height - publicHeight;
        var attacker = _privateTip.Proposer ?? 0;

        if (lead > 0 && honestDepth >= confirmations)
        {
            var released = ctx.Chain.PathToGenesis(_privateTip.Hash).TakeWhile(b => b.Private).Reverse().ToList();
            foreach (var b in released) b.Private = false;
            ctx.Metrics.PrivateReleases++;
            ctx.Trace.Emit(TraceKind.PrivateRelease, t, attacker, block: _privateTip.Short, data: new Dictionary<string, object>
            {
                ["blocks"] = released.Count,
                ["lead"] = lead,
                ["honestDepth"] = honestDepth,
                ["confirmations"] = confirmations
            });
            foreach (var b in released) ctx.OfferBlock(attacker, b);
            foreach (var edge in ctx.Gossip(attacker, t, "block", _privateTip.Short))
                deliveries.Enqueue((edge.To, _privateTip.Hash), (edge.ArriveT, seq++));
            var tip = _privateTip;
            _release = (tip.Hash, (int)honestDepth, attacker);
            _privateTip = null;
            _attackBase = null;
            publicFound = true;
            return tip;
        }

        if (publicHeight - _privateTip.Height >= (int)ctx.P("attackerGiveUp"))
        {
            foreach (var b in ctx.Chain.PathToGenesis(_privateTip.Hash).TakeWhile(b => b.Private)) b.Orphan = true;
            ctx.Note(t, $"Attacker abandons its private chain ({publicHeight - _privateTip.Height} blocks behind)", attacker);
            _attackAbandoned++;
            _privateTip = null;
            _attackBase = null;
        }
        return null;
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

    private void Retarget(EngineContext ctx, double t, double target)
    {
        var window = (int)ctx.P("retargetWindow");
        var head = ctx.Chain.Head;
        if (window <= 0 || head.Height - _lastRetargetHeight < window) return;

        var recent = ctx.Chain.PathToGenesis(head.Hash).Take(window + 1).ToList();
        if (recent.Count < 2) return;
        var actual = (recent[0].T - recent[^1].T) / (recent.Count - 1);
        if (actual <= 0) return;
        var factor = Math.Clamp(target / actual, 0.25, 4);
        _difficulty *= factor;
        _lastRetargetHeight = head.Height;
        _retargets++;
        for (var i = 0; i < ctx.N; i++) _nextFind[i] = SampleFind(ctx, i, t);
        ctx.Trace.Emit(TraceKind.Note, t, data: new Dictionary<string, object>
        {
            ["text"] = $"Difficulty retarget ×{factor:F2} (blocks averaged {actual / 1000:F1}s against a {target / 1000:F1}s target)",
            ["retarget"] = Math.Round(factor, 4),
            ["difficulty"] = Math.Round(_difficulty / _initialDifficulty, 4)
        });
    }

    public Dictionary<string, object> Snapshot(EngineContext ctx)
    {
        var total = ctx.Nodes.Sum(n => n.Power);
        var snapshot = new Dictionary<string, object>
        {
            ["difficulty"] = Math.Round(_difficulty / _initialDifficulty, 4),
            ["share"] = ctx.Nodes.Select(n => Math.Round(n.Power / total, 4)).ToArray()
        };
        if (_privateTip != null)
        {
            snapshot["privateTip"] = _privateTip.Short;
            snapshot["privateLead"] = _privateTip.Height - PublicTipHeight(ctx);
        }
        return snapshot;
    }

    public Dictionary<string, object> HeaderInfo(EngineContext ctx)
    {
        var total = ctx.Nodes.Sum(n => n.Power);
        var attacker = ctx.Nodes.Where(n => n.Byzantine).Sum(n => n.Power);
        return new Dictionary<string, object>
        {
            ["hashUnit"] = "TH/s",
            ["share"] = ctx.Nodes.Select(n => Math.Round(n.Power / total, 4)).ToArray(),
            ["attackerShare"] = Math.Round(attacker / total, 4),
            ["rule"] = "Longest chain wins; ties keep the first block seen"
        };
    }

    public Dictionary<string, object> GetMetrics(EngineContext ctx)
    {
        var total = ctx.Nodes.Sum(n => n.Power);
        return new Dictionary<string, object>
        {
            ["difficulty"] = Math.Round(_difficulty / _initialDifficulty, 4),
            ["retargets"] = _retargets,
            ["energyKWh"] = Math.Round(_energyJoules / 3.6e6, 4),
            ["nakamoto"] = FairnessMetrics.NakamotoCoefficient(ctx.Nodes.Select(n => n.Power), 0.5),
            ["attackerShare"] = Math.Round(ctx.Nodes.Where(n => n.Byzantine).Sum(n => n.Power) / total, 4),
            ["doubleSpends"] = _doubleSpends,
            ["attackAttempts"] = _attackAttempts,
            ["attackAbandoned"] = _attackAbandoned
        };
    }

    public int? CurrentLeader(EngineContext ctx) =>
        Enumerable.Range(0, ctx.N).Where(ctx.Up).OrderByDescending(i => ctx.Nodes[i].Power).Cast<int?>().FirstOrDefault();
}
