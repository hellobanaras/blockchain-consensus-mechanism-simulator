using Consensus.Core.Enums;
using Consensus.Core.Models;
using Consensus.Core.Simulation.Engine;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Core.Tests;

public class InvariantTests
{
    public static IEnumerable<object[]> Scenarios()
    {
        foreach (var algorithm in Runs.All)
        foreach (var seed in new[] { 3, 17 })
            yield return [algorithm, seed];
    }

    private static CreateSimulationRequest Stressed(ConsensusAlgorithm algorithm, int seed) =>
        Runs.Request(algorithm, nodes: 8, rounds: 30, byzantine: 1, seed: seed, latencyMs: 120, blockMs: 900,
            topology: NetworkTopologyType.Ring,
            faults:
            [
                new FaultCommand { Type = FaultTypes.Crash, Target = "leader", AtRound = 5, DurationSeconds = 4 },
                new FaultCommand { Type = FaultTypes.Partition, AtRound = 12 },
                new FaultCommand { Type = FaultTypes.Heal, AtRound = 18 },
                new FaultCommand { Type = FaultTypes.Latency, AtRound = 22, LatencyScale = 3 }
            ]);

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void FinalBlocksStayCanonicalOrAreReportedAsReverted(ConsensusAlgorithm algorithm, int seed)
    {
        var engine = Runs.Engine(Stressed(algorithm, seed));
        var final = new HashSet<string>();
        var reverted = 0;
        while (!engine.Finished)
        {
            var trace = engine.PlanNextRound();
            var reportedNow = trace.Events.Where(e => e.Kind == TraceKind.Reorg && e.Data!.ContainsKey("revertedSettled"))
                .SelectMany(e => (IEnumerable<string>)e.Data!["revertedSettled"]).ToHashSet();
            foreach (var hash in final.ToList())
            {
                var block = engine.Context.Chain.Get(hash)!;
                if (block.Canonical) continue;
                Assert.True(engine.Protocol.ProbabilisticFinality, $"final block {hash[..8]} left the canonical chain in round {engine.Round}");
                Assert.False(block.Final);
                Assert.Contains(block.Short, reportedNow);
                final.Remove(hash);
                reverted++;
            }
            foreach (var block in engine.Context.Chain.All.Where(b => b.Final)) final.Add(block.Hash);
        }
        Assert.Equal(reverted, (int)Runs.Metric(engine, "settledReverted"));
        if (!engine.Protocol.ProbabilisticFinality) Assert.Equal(0.0, Runs.Metric(engine, "safetyViolations"));
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void CanonicalChainIsOnePathFromGenesis(ConsensusAlgorithm algorithm, int seed)
    {
        var (engine, _) = Runs.Run(Stressed(algorithm, seed));
        var chain = engine.Context.Chain;
        var canonical = chain.All.Where(b => b.Canonical).OrderBy(b => b.Height).ToList();
        Assert.Equal(canonical.Select(b => b.Height), Enumerable.Range(0, canonical.Count).Select(h => (long)h));
        Assert.Equal(chain.PathToGenesis(chain.Head.Hash).Select(b => b.Hash).Reverse(), canonical.Select(b => b.Hash));
        Assert.All(chain.All.Where(b => b.Parent != null), b => Assert.NotNull(chain.Get(b.Parent)));
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void MessagesNeverArriveBeforeTheyAreSentAndEventsAreOrdered(ConsensusAlgorithm algorithm, int seed)
    {
        var (_, traces) = Runs.Run(Stressed(algorithm, seed));
        foreach (var trace in traces)
        {
            Assert.True(trace.EndT >= trace.StartT);
            Assert.Equal(trace.Events.OrderBy(e => e.T).ThenBy(e => e.Seq).Select(e => e.Seq), trace.Events.Select(e => e.Seq));
            Assert.All(trace.Events, e =>
            {
                Assert.InRange(e.T, trace.StartT, trace.EndT);
                if (e.Kind == TraceKind.MsgSend) Assert.True(e.Arrive >= e.T, $"message at {e.T} arrives at {e.Arrive}");
            });
            Assert.Equal(trace.Outcome.Messages, trace.Events.Count(e => e.Kind == TraceKind.MsgSend));
        }
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void NothingIsDeliveredAcrossAnActivePartition(ConsensusAlgorithm algorithm, int seed)
    {
        var (_, traces) = Runs.Run(Stressed(algorithm, seed));
        var partitioned = traces.Where(t => t.Snapshot.Partition != null).ToList();
        Assert.NotEmpty(partitioned);
        foreach (var trace in partitioned)
        {
            var group = new Dictionary<int, int>();
            for (var g = 0; g < trace.Snapshot.Partition!.Length; g++)
                foreach (var node in trace.Snapshot.Partition[g]) group[node] = g;
            if (trace.Events.Any(e => e.Kind is TraceKind.FaultApplied or TraceKind.FaultCleared)) continue;

            foreach (var send in trace.Events.Where(e => e.Kind == TraceKind.MsgSend && e.Data?.ContainsKey("drop") != true))
                Assert.Equal(group[send.Node!.Value], group[send.To!.Value]);
        }
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void CrashedNodesDoNotSend(ConsensusAlgorithm algorithm, int seed)
    {
        var (_, traces) = Runs.Run(Stressed(algorithm, seed));
        foreach (var trace in traces.Where(t => t.Snapshot.Down.Length > 0))
        {
            if (trace.Events.Any(e => e.Kind is TraceKind.FaultApplied or TraceKind.FaultCleared)) continue;
            Assert.DoesNotContain(trace.Events, e => e.Kind == TraceKind.MsgSend && trace.Snapshot.Down.Contains(e.Node!.Value));
        }
    }

    [Fact]
    public void SnapshotsLetARendererSeekWithoutHistory()
    {
        var (engine, traces) = Runs.Run(Runs.Request(Runs.Pow, rounds: 10));
        Assert.Equal(engine.Header.Nodes.Count, traces[^1].Snapshot.Heads.Length);
        Assert.NotEmpty(traces[^1].Snapshot.Chain);
        Assert.True(traces[^1].Snapshot.Proto.ContainsKey("difficulty"));
    }

    [Fact]
    public void FaultsAndPoliciesApplyAtTheNextRoundStart()
    {
        var engine = Runs.Engine(Runs.Request(Runs.Pow, rounds: 10));
        engine.PlanNextRound();
        engine.EnqueueFault(new FaultCommand { Type = FaultTypes.Crash, Nodes = [2] });
        Assert.True(engine.EnqueuePolicy("confirmations", 5));
        var trace = engine.PlanNextRound();
        Assert.Empty(trace.Snapshot.Down);
        var applied = Assert.Single(trace.Events, e => e.Kind == TraceKind.FaultApplied);
        Assert.Equal(trace.StartT, applied.T);
        Assert.Contains(trace.Events, e => e.Kind == TraceKind.PolicyChanged);
        Assert.Equal(5, engine.Context.P("confirmations"));
        Assert.Contains(2, engine.PlanNextRound().Snapshot.Down);
    }

    [Fact]
    public void AutomaticRecoveryRestoresACrashedNode()
    {
        var (_, traces) = Runs.Run(Runs.Request(Runs.Pbft, rounds: 8,
            faults: [new FaultCommand { Type = FaultTypes.Crash, Nodes = [3], AtRound = 2, DurationSeconds = 3 }]));
        Assert.Contains(traces, t => t.Snapshot.Down.Contains(3));
        Assert.Contains(traces.SelectMany(t => t.Events), e => e.Kind == TraceKind.FaultCleared);
        Assert.DoesNotContain(3, traces[^1].Snapshot.Down);
    }
}
