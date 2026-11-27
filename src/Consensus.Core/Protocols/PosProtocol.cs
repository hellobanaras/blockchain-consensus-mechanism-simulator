using Consensus.Core.Analytics;
using Consensus.Core.Enums;
using Consensus.Core.Interfaces;
using Consensus.Core.Simulation.Chain;
using Consensus.Core.Simulation.Engine;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Core.Protocols;

/// <summary>
/// Slot-based proof of stake reduced from Ethereum's Gasper to what fits on one stage.
/// Each round is one slot with one proposer drawn by stake weight. Validators attest to
/// the block they see, and attestations flow to the proposer acting as aggregator. An
/// epoch whose slots gathered on average at least the threshold of active stake is
/// justified, and two consecutive justified epochs finalize the earlier checkpoint
/// (Casper FFG). A proposer that signs two blocks for one slot is slashed and ejected.
/// </summary>
public sealed class PosProtocol : IConsensusProtocol
{
    private readonly Dictionary<long, double> _epochWeight = new();
    private readonly Dictionary<long, string> _epochCheckpoint = new();
    private readonly HashSet<long> _justified = new();
    private long _finalizedEpoch = -1;
    private double _issued;
    private double _slashedStake;
    private int? _lastProposer;

    public ConsensusAlgorithm Algorithm => ConsensusAlgorithm.ProofOfStake;
    public string Name => "Proof of Stake";
    public string ShortName => "PoS";
    public int MinimumNodes => 3;
    public bool ProbabilisticFinality => false;
    public string DefaultByzantineBehavior => "equivocate";
    public IReadOnlyList<string> ByzantineBehaviors { get; } = ["equivocate", "silent"];

    public IReadOnlyList<PolicyDescriptor> PolicyDefaults(EngineContext ctx) =>
    [
        new PolicyDescriptor
        {
            Key = "slotMs", Label = "Slot length", Min = 200, Max = 60000, Step = 100, Value = ctx.Config.BlockTimeMs, Unit = "ms",
            Help = "One proposer per slot. Ethereum uses 12 s."
        },
        new PolicyDescriptor
        {
            Key = "slotsPerEpoch", Label = "Slots per epoch", Min = 2, Max = 32, Step = 1, Value = 4,
            Help = "Finality is decided per epoch. Ethereum uses 32 slots; fewer slots make finality visible sooner."
        },
        new PolicyDescriptor
        {
            Key = "justifyThreshold", Label = "Justification threshold", Min = 0.5, Max = 0.95, Step = 0.01, Value = 2.0 / 3,
            Help = "Share of active stake that must attest in an epoch for its checkpoint to be justified."
        },
        new PolicyDescriptor
        {
            Key = "blockReward", Label = "Issuance per slot", Min = 0, Max = 50, Step = 0.5, Value = 2, Unit = "coins",
            Help = "New coins per slot: 1/8 to the proposer, 7/8 to attesters by stake. Rewards compound into stake."
        },
        new PolicyDescriptor
        {
            Key = "slashFraction", Label = "Slashing penalty", Min = 0.01, Max = 1, Step = 0.01, Value = 0.25,
            Help = "Share of stake burned when a validator signs two blocks for one slot. The validator is also ejected."
        }
    ];

    public void Initialize(EngineContext ctx)
    {
        _epochWeight.Clear();
        _epochCheckpoint.Clear();
        _justified.Clear();
        _finalizedEpoch = -1;
        _issued = 0;
        _slashedStake = 0;
    }

    private static bool Active(EngineContext ctx, int i) => !ctx.Nodes[i].Slashed && ctx.Nodes[i].Stake > 0;

    private static double ActiveStake(EngineContext ctx) =>
        Enumerable.Range(0, ctx.N).Where(i => Active(ctx, i)).Sum(i => ctx.Nodes[i].Stake);

    private static int PickProposer(EngineContext ctx)
    {
        var total = ActiveStake(ctx);
        var r = ctx.Rng.NextDouble() * total;
        var last = 0;
        for (var i = 0; i < ctx.N; i++)
        {
            if (!Active(ctx, i)) continue;
            last = i;
            r -= ctx.Nodes[i].Stake;
            if (r < 0) return i;
        }
        return last;
    }

    public void PlanRound(EngineContext ctx)
    {
        var t0 = ctx.Now;
        var slotMs = ctx.P("slotMs");
        var slotsPerEpoch = (int)ctx.P("slotsPerEpoch");
        var slot = ctx.Round;
        var epoch = (slot - 1) / slotsPerEpoch;
        var lastSlotOfEpoch = slot % slotsPerEpoch == 0;
        var totalStake = ActiveStake(ctx);
        var proposer = PickProposer(ctx);
        _lastProposer = proposer;
        var proposeT = t0 + 2;
        var attestDeadline = t0 + slotMs * 2 / 3;

        ctx.Trace.Emit(TraceKind.LeaderElected, t0, proposer, data: new Dictionary<string, object>
        {
            ["slot"] = slot,
            ["epoch"] = epoch,
            ["share"] = Math.Round(ctx.Nodes[proposer].Stake / Math.Max(totalStake, 1e-9), 4)
        });

        double attested = 0;
        SimBlock? produced = null;

        if (!ctx.Up(proposer) || ctx.Behavior(proposer) == "silent")
        {
            ctx.Metrics.SlotsMissed++;
            ctx.Nodes[proposer].MissedSlots++;
            ctx.Trace.Emit(TraceKind.SlotMissed, t0 + slotMs / 3, proposer, data: new Dictionary<string, object> { ["slot"] = slot });
            ctx.Outcome.Reason = ctx.Up(proposer) ? "Proposer withheld its block" : "Proposer is offline: empty slot";

            var aggregator = Enumerable.Range(1, ctx.N).Select(k => (proposer + k) % ctx.N)
                .FirstOrDefault(i => ctx.Up(i) && Active(ctx, i) && ctx.Honest(i), -1);
            if (aggregator >= 0)
            {
                var attestT = t0 + slotMs / 3;
                var arrivals = Enumerable.Range(0, ctx.N).Select(i => (i, attestT)).ToList();
                attested = CollectAttestations(ctx, ctx.Chain.LocalHead(aggregator), aggregator, arrivals, attestDeadline,
                    totalStake, emptySlot: true);
            }
        }
        else if (ctx.Behavior(proposer) == "equivocate")
        {
            produced = Equivocate(ctx, proposer, proposeT, attestDeadline, totalStake, out attested);
        }
        else
        {
            var parent = ctx.Chain.LocalHead(proposer);
            produced = ctx.Chain.Add(ctx.NewBlock(parent, proposer, proposeT, salt: $"slot{slot}"));
            ctx.OfferBlock(proposer, produced);
            ctx.Nodes[proposer].BlocksProduced++;
            ctx.Trace.Emit(TraceKind.BlockFound, proposeT, proposer, block: produced.Short, data: new Dictionary<string, object>
            {
                ["slot"] = slot,
                ["h"] = produced.Height,
                ["parent"] = parent.Short
            });

            var arrivals = new List<(int Node, double T)> { (proposer, proposeT) };
            foreach (var edge in ctx.Gossip(proposer, proposeT, "block", produced.Short, node => ctx.Up(node)))
                arrivals.Add((edge.To, edge.ArriveT));
            attested = CollectAttestations(ctx, produced, proposer, arrivals, attestDeadline, totalStake);
        }

        if (produced != null)
        {
            ctx.Outcome.BlocksProduced = 1;
            PayRewards(ctx, proposer, produced, attested, totalStake, t0 + slotMs * 0.9);
        }

        _epochWeight[epoch] = _epochWeight.GetValueOrDefault(epoch) + attested / Math.Max(totalStake, 1e-9);

        var lastFinal = ctx.Chain.LastFinal();
        ctx.ResolveLongestChain(t0 + slotMs * 0.95, lastFinal);
        if (lastSlotOfEpoch) CloseEpoch(ctx, epoch, slotsPerEpoch, t0 + slotMs * 0.97);

        ctx.Outcome.Success = produced != null && ctx.Chain.Get(produced.Hash)?.Canonical == true;
        ctx.Outcome.Leader = proposer;
        ctx.Outcome.Block = produced?.Short;
        if (produced != null && !ctx.Outcome.Success) ctx.Outcome.Reason ??= "Block lost the fork choice";
        ctx.RoundEnd = t0 + slotMs;
    }

    private double CollectAttestations(EngineContext ctx, SimBlock block, int aggregator, List<(int Node, double T)> arrivals,
        double deadline, double totalStake, bool emptySlot = false)
    {
        var votes = new List<(double Arrive, int From, double Stake)>();
        foreach (var (node, t) in arrivals.OrderBy(a => a.T).ThenBy(a => a.Node))
        {
            if (!ctx.Up(node) || !Active(ctx, node) || ctx.Behavior(node) == "silent") continue;
            if (emptySlot)
            {
                if (ctx.Chain.LocalHead(node).Hash != block.Hash) continue;
            }
            else
            {
                if (node != aggregator && !ctx.OfferBlock(node, block) && ctx.Chain.LocalHead(node).Hash != block.Hash) continue;
                if (node != aggregator)
                {
                    ctx.Trace.Emit(TraceKind.BlockAccepted, t, node, block: block.Short,
                        data: new Dictionary<string, object> { ["h"] = block.Height });
                }
            }
            if (t > deadline) continue;
            if (node == aggregator)
            {
                votes.Add((t, node, ctx.Nodes[node].Stake));
                continue;
            }
            var d = ctx.Send(node, aggregator, t, "attest", block.Short,
                new Dictionary<string, object> { ["stake"] = Math.Round(ctx.Nodes[node].Stake, 2) });
            if (d.Delivered && d.ArriveT <= deadline + ctx.P("slotMs") / 3) votes.Add((d.ArriveT, node, ctx.Nodes[node].Stake));
        }

        var threshold = ctx.P("justifyThreshold") * totalStake;
        double weight = 0;
        var reached = false;
        foreach (var (arrive, from, stake) in votes.OrderBy(v => v.Arrive).ThenBy(v => v.From))
        {
            weight += stake;
            if (reached || weight < threshold) continue;
            reached = true;
            if (!emptySlot)
            {
                block.Meta["supermajority"] = true;
                ctx.Outcome.CommitLatencyMs = TraceJson.R(arrive - ctx.Now);
            }
            ctx.Trace.Emit(TraceKind.QuorumReached, arrive, aggregator, block: block.Short, data: new Dictionary<string, object>
            {
                ["share"] = Math.Round(weight / totalStake, 4),
                ["need"] = Math.Round(ctx.P("justifyThreshold"), 4),
                ["votes"] = votes.Count(v => v.Arrive <= arrive),
                ["head"] = emptySlot
            });
        }
        if (!emptySlot) block.Meta["att"] = Math.Round(weight / Math.Max(totalStake, 1e-9), 4);
        return weight;
    }

    private SimBlock? Equivocate(EngineContext ctx, int proposer, double t, double deadline, double totalStake, out double attested)
    {
        var parent = ctx.Chain.LocalHead(proposer);
        var a = ctx.Chain.Add(ctx.NewBlock(parent, proposer, t, salt: $"slot{ctx.Round}a"));
        var b = ctx.Chain.Add(ctx.NewBlock(parent, proposer, t, salt: $"slot{ctx.Round}b"));
        ctx.Nodes[proposer].BlocksProduced++;
        ctx.Metrics.Equivocations++;
        ctx.Trace.Emit(TraceKind.Equivocation, t, proposer, data: new Dictionary<string, object>
        {
            ["slot"] = ctx.Round,
            ["blocks"] = new[] { a.Short, b.Short }
        });

        var arrivalsA = new List<(int, double)> { (proposer, t) };
        var arrivalsB = new List<(int, double)>();
        var detectT = double.PositiveInfinity;
        var detector = -1;
        var k = 0;
        for (var j = 0; j < ctx.N; j++)
        {
            if (j == proposer) continue;
            var block = k++ % 2 == 0 ? a : b;
            var d = ctx.Send(proposer, j, t, "block", block.Short);
            if (!d.Delivered) continue;
            (block == a ? arrivalsA : arrivalsB).Add((j, d.ArriveT));
            var relay = d.ArriveT + ctx.Network.BaseLatencyMs;
            if (ctx.Honest(j) && relay < detectT)
            {
                detectT = relay;
                detector = j;
            }
        }

        var weightA = CollectAttestations(ctx, a, proposer, arrivalsA, deadline, totalStake);
        var weightB = CollectAttestations(ctx, b, proposer, arrivalsB, deadline, totalStake);
        attested = Math.Max(weightA, weightB);

        if (detector >= 0)
        {
            var node = ctx.Nodes[proposer];
            var penalty = node.Stake * ctx.P("slashFraction");
            node.Stake -= penalty;
            node.Slashed = true;
            _slashedStake += penalty;
            ctx.Metrics.Slashes++;
            ctx.Trace.Emit(TraceKind.Slash, detectT, proposer, data: new Dictionary<string, object>
            {
                ["reporter"] = detector,
                ["burned"] = Math.Round(penalty, 2),
                ["blocks"] = new[] { a.Short, b.Short }
            });
        }
        return weightA >= weightB ? a : b;
    }

    private void PayRewards(EngineContext ctx, int proposer, SimBlock block, double attested, double totalStake, double t)
    {
        var reward = ctx.P("blockReward");
        if (reward <= 0 || totalStake <= 0) return;
        var participation = attested / totalStake;
        var proposerCut = ctx.Nodes[proposer].Slashed ? 0 : reward / 8 * participation;
        ctx.Nodes[proposer].Stake += proposerCut;
        _issued += proposerCut;

        var attesterPool = reward * 7 / 8 * participation;
        if (attested > 0)
        {
            for (var i = 0; i < ctx.N; i++)
            {
                if (!Active(ctx, i) || !ctx.Up(i) || ctx.Behavior(i) == "silent") continue;
                if (ctx.Chain.LocalHead(i).Hash != block.Hash && i != proposer) continue;
                var cut = attesterPool * ctx.Nodes[i].Stake / attested;
                ctx.Nodes[i].Stake += cut;
                _issued += cut;
            }
        }
        ctx.Trace.Emit(TraceKind.Reward, t, proposer, block: block.Short, data: new Dictionary<string, object>
        {
            ["proposer"] = Math.Round(proposerCut, 3),
            ["attesters"] = Math.Round(attesterPool, 3),
            ["participation"] = Math.Round(participation, 4)
        });
    }

    private void CloseEpoch(EngineContext ctx, long epoch, int slotsPerEpoch, double t)
    {
        var average = _epochWeight.GetValueOrDefault(epoch) / slotsPerEpoch;
        var justified = average >= ctx.P("justifyThreshold");
        var checkpoint = ctx.Chain.Head;
        _epochCheckpoint[epoch] = checkpoint.Hash;
        if (justified) _justified.Add(epoch);

        ctx.Trace.Emit(TraceKind.Checkpoint, t, checkpoint.Proposer, block: checkpoint.Short, data: new Dictionary<string, object>
        {
            ["epoch"] = epoch,
            ["justified"] = justified,
            ["participation"] = Math.Round(average, 4),
            ["need"] = Math.Round(ctx.P("justifyThreshold"), 4)
        });

        if (!justified || !_justified.Contains(epoch - 1) || !_epochCheckpoint.TryGetValue(epoch - 1, out var previous)) return;
        if (ctx.Chain.Get(previous) is not { Canonical: true } prevBlock) return;

        _finalizedEpoch = epoch - 1;
        foreach (var block in ctx.Chain.FinalizeUpTo(prevBlock.Hash, t))
        {
            ctx.Trace.Emit(TraceKind.Finalized, t, block.Proposer, block: block.Short, data: new Dictionary<string, object>
            {
                ["h"] = block.Height,
                ["epoch"] = epoch - 1,
                ["rule"] = "Casper FFG: two consecutive justified epochs"
            });
        }
    }

    public Dictionary<string, object> Snapshot(EngineContext ctx)
    {
        var slotsPerEpoch = (int)ctx.P("slotsPerEpoch");
        var slot = Math.Max(ctx.Round, 1);
        return new Dictionary<string, object>
        {
            ["slot"] = slot,
            ["epoch"] = (slot - 1) / slotsPerEpoch,
            ["slotInEpoch"] = (slot - 1) % slotsPerEpoch,
            ["justifiedEpoch"] = _justified.Count > 0 ? _justified.Max() : -1,
            ["finalizedEpoch"] = _finalizedEpoch,
            ["slashed"] = ctx.Nodes.Where(n => n.Slashed).Select(n => n.Index).ToArray()
        };
    }

    public Dictionary<string, object> HeaderInfo(EngineContext ctx) => new()
    {
        ["rule"] = "Stake-weighted proposer per slot; ≥ 2/3 attesting stake justifies an epoch; two justified epochs finalize",
        ["slotsPerEpoch"] = ctx.P("slotsPerEpoch"),
        ["threshold"] = Math.Round(ctx.P("justifyThreshold"), 4)
    };

    public Dictionary<string, object> GetMetrics(EngineContext ctx) => new()
    {
        ["stakeGini"] = Math.Round(FairnessMetrics.ComputeGini(ctx.Nodes.Select(n => (int)Math.Round(n.Stake))), 4),
        ["nakamoto"] = FairnessMetrics.NakamotoCoefficient(ctx.Nodes.Where(n => !n.Slashed).Select(n => n.Stake), 1.0 / 3),
        ["issued"] = Math.Round(_issued, 3),
        ["slashedStake"] = Math.Round(_slashedStake, 3),
        ["justifiedEpochs"] = _justified.Count,
        ["finalizedEpoch"] = _finalizedEpoch
    };

    public int? CurrentLeader(EngineContext ctx) =>
        _lastProposer ?? Enumerable.Range(0, ctx.N).Where(i => Active(ctx, i)).OrderByDescending(i => ctx.Nodes[i].Stake)
            .Cast<int?>().FirstOrDefault();
}
