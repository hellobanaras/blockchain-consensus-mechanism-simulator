using Consensus.Core.Enums;
using Consensus.Core.Simulation.Engine;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Core.Interfaces;

/// <summary>
/// A consensus protocol plans one round at a time in virtual time. Planning is
/// synchronous and must draw randomness only from <see cref="EngineContext.Rng"/>
/// and timing only from <see cref="EngineContext.Network"/>, so a seed fully
/// determines the trace.
/// </summary>
public interface IConsensusProtocol
{
    ConsensusAlgorithm Algorithm { get; }
    string Name { get; }
    string ShortName { get; }
    int MinimumNodes { get; }
    bool ProbabilisticFinality { get; }

    /// <summary>Behaviour given to Byzantine nodes when the request does not choose one.</summary>
    string DefaultByzantineBehavior { get; }

    IReadOnlyList<string> ByzantineBehaviors { get; }

    IReadOnlyList<PolicyDescriptor> PolicyDefaults(EngineContext ctx);

    void Initialize(EngineContext ctx);

    /// <summary>
    /// Emits the round's events through <see cref="EngineContext.Trace"/>, mutates
    /// <see cref="EngineContext.Chain"/>, fills <see cref="EngineContext.Outcome"/> and
    /// sets <see cref="EngineContext.RoundEnd"/>.
    /// </summary>
    void PlanRound(EngineContext ctx);

    /// <summary>Protocol state a renderer needs to draw the start of the next round.</summary>
    Dictionary<string, object> Snapshot(EngineContext ctx);

    /// <summary>Static facts for the trace header (thresholds, schedules, formulas).</summary>
    Dictionary<string, object> HeaderInfo(EngineContext ctx);

    Dictionary<string, object> GetMetrics(EngineContext ctx);

    /// <summary>The node a "crash the leader" fault should hit, if the protocol has one.</summary>
    int? CurrentLeader(EngineContext ctx);
}
