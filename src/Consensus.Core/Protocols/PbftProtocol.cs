using Consensus.Core.Enums;
using Consensus.Core.Interfaces;
using Consensus.Core.Simulation.Chain;
using Consensus.Core.Simulation.Engine;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Core.Protocols;

/// <summary>
/// PBFT (Castro &amp; Liskov, OSDI 1999): one consensus instance per round. A replica is
/// prepared once it holds the pre-prepare and 2f matching prepares from backups, and
/// commits once it holds 2f+1 matching commits. Replicas whose timer expires vote for
/// view v+1; f+1 such votes pull the rest along and 2f+1 let the new primary send
/// NEW-VIEW, re-proposing any block that was already prepared.
/// </summary>
public sealed class PbftProtocol : IConsensusProtocol
{
    private int _view;
    private long _sequence;

    public ConsensusAlgorithm Algorithm => ConsensusAlgorithm.PracticalByzantineFaultTolerance;
    public string Name => "Practical Byzantine Fault Tolerance";
    public string ShortName => "PBFT";
    public int MinimumNodes => 4;
    public bool ProbabilisticFinality => false;
    public string DefaultByzantineBehavior => "silent";
    public IReadOnlyList<string> ByzantineBehaviors { get; } = ["silent", "equivocate"];

    public static int F(int n) => (n - 1) / 3;

    public IReadOnlyList<PolicyDescriptor> PolicyDefaults(EngineContext ctx)
    {
        var diameter = Math.Max(ctx.Network.Diameter(), ctx.Config.LatencyMs);
        var timeout = Math.Round(Math.Max(200, diameter * 8) / 10) * 10;
        return
        [
            new PolicyDescriptor
            {
                Key = "viewTimeoutMs", Label = "View-change timeout", Min = 50, Max = 20000, Step = 10, Value = timeout,
                Unit = "ms", Help = "How long a replica waits for a commit before voting to replace the primary. It doubles after every failed view."
            },
            new PolicyDescriptor
            {
                Key = "batchIntervalMs", Label = "Request interval", Min = 0, Max = 60000, Step = 50,
                Value = ctx.Config.BlockTimeMs, Unit = "ms", Help = "Idle time between client batches. Each batch is one consensus instance."
            },
            new PolicyDescriptor
            {
                Key = "maxViewChanges", Label = "View changes per batch", Min = 1, Max = 8, Step = 1, Value = 4,
                Help = "After this many failed views the batch is abandoned and the round fails (liveness lost)."
            }
        ];
    }

    public void Initialize(EngineContext ctx)
    {
        _view = 0;
        _sequence = 0;
    }

    public void PlanRound(EngineContext ctx)
    {
        var instance = new Instance(ctx, _view);
        instance.Run();

        var n = ctx.N;
        var f = F(n);
        var t0 = ctx.Now;
        var honestCommits = Enumerable.Range(0, n)
            .Where(i => ctx.Honest(i) && instance.Committed[i] != null)
            .ToList();
        var byDigest = honestCommits
            .GroupBy(i => instance.Committed[i]!)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Min(i => instance.CommittedAt[i]))
            .ToList();

        if (byDigest.Count == 0)
        {
            var live = Enumerable.Range(0, n).Where(i => ctx.Up(i) && ctx.Behavior(i) != "silent").ToList();
            var connected = live.Select(i => live.Count(j => ctx.Network.Reachable(i, j))).DefaultIfEmpty(0).Max();
            var honest = Enumerable.Range(0, n).Count(i => ctx.Up(i) && ctx.Honest(i));
            ctx.Outcome.Success = false;
            ctx.Outcome.Reason = live.Count < 2 * f + 1
                ? $"No quorum: {live.Count} of {n} replicas respond, 2f+1 = {2 * f + 1} needed"
                : connected < 2 * f + 1
                    ? $"No quorum: at most {connected} of {n} replicas can reach each other, 2f+1 = {2 * f + 1} needed"
                    : honest < 2 * f + 1
                        ? $"Liveness lost: only {honest} honest replicas, 2f+1 = {2 * f + 1} needed to agree on a view"
                        : $"No commit after {instance.ViewChanges} view change(s)";
            _view = Math.Max(_view + 1, instance.HighestView());
        }
        else
        {
            var winner = instance.Proposals[byDigest[0].Key];
            var decidedAt = byDigest[0].Select(i => instance.CommittedAt[i]).OrderBy(x => x).ToList();
            var decideT = decidedAt[Math.Min(f, decidedAt.Count - 1)];

            ctx.Chain.Add(winner);
            foreach (var i in byDigest[0]) ctx.Chain.SetLocalHead(i, winner.Hash);
            ctx.ApplyCanonical(winner, decideT);
            foreach (var final in ctx.Chain.FinalizeUpTo(winner.Hash, decideT))
            {
                ctx.Trace.Emit(TraceKind.Finalized, decideT, final.Proposer, block: final.Short,
                    data: new Dictionary<string, object> { ["h"] = final.Height, ["rule"] = "2f+1 commits" });
            }

            foreach (var conflicting in byDigest.Skip(1))
            {
                var block = instance.Proposals[conflicting.Key];
                block.Final = true;
                block.FinalizedT = conflicting.Min(i => instance.CommittedAt[i]);
                block.Meta["conflict"] = true;
                ctx.Chain.Add(block);
                foreach (var i in conflicting) ctx.Chain.SetLocalHead(i, block.Hash);
                ctx.Metrics.SafetyViolations++;
                ctx.Trace.Emit(TraceKind.SafetyViolation, block.FinalizedT.Value, block.Proposer, block: block.Short,
                    data: new Dictionary<string, object>
                    {
                        ["a"] = winner.Short,
                        ["b"] = block.Short,
                        ["replicasA"] = byDigest[0].ToArray(),
                        ["replicasB"] = conflicting.ToArray(),
                        ["f"] = f,
                        ["byzantine"] = ctx.Nodes.Count(x => x.Byzantine)
                    });
            }

            _sequence++;
            _view = instance.DecidedView(winner.Hash);
            ctx.Outcome.Success = true;
            ctx.Outcome.Leader = winner.Proposer;
            ctx.Outcome.Block = winner.Short;
            ctx.Outcome.CommitLatencyMs = TraceJson.R(decideT - t0);
            ctx.Outcome.BlocksProduced = 1;
            if (winner.Proposer is { } p) ctx.Nodes[p].BlocksProduced++;
        }

        ctx.RoundEnd = Math.Max(ctx.RoundEnd, t0 + ctx.P("batchIntervalMs"));
    }

    public Dictionary<string, object> Snapshot(EngineContext ctx) => new()
    {
        ["view"] = _view,
        ["primary"] = _view % ctx.N,
        ["f"] = F(ctx.N),
        ["seq"] = _sequence
    };

    public Dictionary<string, object> HeaderInfo(EngineContext ctx)
    {
        var f = F(ctx.N);
        return new Dictionary<string, object>
        {
            ["f"] = f,
            ["prepareQuorum"] = 2 * f,
            ["commitQuorum"] = 2 * f + 1,
            ["rule"] = "n ≥ 3f + 1",
            ["phases"] = new[] { "pre-prepare", "prepare", "commit" }
        };
    }

    public Dictionary<string, object> GetMetrics(EngineContext ctx) => new()
    {
        ["view"] = _view,
        ["f"] = F(ctx.N),
        ["faultTolerance"] = F(ctx.N),
        ["nakamoto"] = F(ctx.N) + 1
    };

    public int? CurrentLeader(EngineContext ctx) => _view % ctx.N;

    private sealed class Instance
    {
        private readonly EngineContext _ctx;
        private readonly EventQueue _queue = new();
        private readonly int _n;
        private readonly int _f;
        private readonly int _startView;
        private readonly int _maxViewChanges;
        private readonly double _timeout;
        private readonly int[] _view;
        private readonly Dictionary<(int View, int Node), string> _accepted = new();
        private readonly Dictionary<(int View, int Node), string> _prepared = new();
        private readonly Dictionary<(int View, int Node, string Digest), HashSet<int>> _prepares = new();
        private readonly Dictionary<(int View, int Node, string Digest), HashSet<int>> _commits = new();
        private readonly Dictionary<(int View, int Node), HashSet<int>> _viewVotes = new();
        private readonly Dictionary<int, List<(int ViewPrepared, string Digest)>> _carried = new();
        private readonly HashSet<(int Node, int View)> _sentViewChange = new();
        private readonly HashSet<int> _newViewSent = new();
        private readonly Dictionary<int, List<string>> _viewDigests = new();
        private readonly Dictionary<string, int> _digestView = new();

        public Instance(EngineContext ctx, int startView)
        {
            _ctx = ctx;
            _n = ctx.N;
            _f = F(_n);
            _startView = startView;
            _maxViewChanges = (int)ctx.P("maxViewChanges");
            _timeout = ctx.P("viewTimeoutMs");
            _view = Enumerable.Repeat(startView, _n).ToArray();
            Committed = new string?[_n];
            CommittedAt = new double[_n];
        }

        public string?[] Committed { get; }
        public double[] CommittedAt { get; }
        public Dictionary<string, SimBlock> Proposals { get; } = new();
        public int ViewChanges { get; private set; }

        public int HighestView() => Enumerable.Range(0, _n).Where(i => _ctx.Up(i) && _ctx.Honest(i))
            .Select(i => _view[i]).DefaultIfEmpty(_startView).Max();

        public int DecidedView(string digest) => _digestView.TryGetValue(digest, out var v) ? v : _startView;

        private int HonestCommitCount => Enumerable.Range(0, _n).Count(i => _ctx.Honest(i) && Committed[i] != null);

        private bool Silent(int i) => _ctx.Behavior(i) == "silent";
        private bool Equivocator(int i) => _ctx.Behavior(i) == "equivocate";
        private bool CanSend(int i) => _ctx.Up(i) && !Silent(i);

        public void Run()
        {
            var t0 = _ctx.Now;
            for (var i = 0; i < _n; i++)
                if (_ctx.Up(i)) StartTimer(i, _startView, t0);
            Propose(_startView, t0, carried: null);

            var horizon = t0 + _timeout * Math.Pow(2, _maxViewChanges + 2) + 10 * Math.Max(_ctx.Network.Diameter(), 1);
            _queue.Run(horizon);
        }

        private void StartTimer(int i, int view, double t)
        {
            if (!_ctx.Honest(i) || Committed[i] != null) return;
            var wait = _timeout * Math.Pow(2, Math.Max(0, view - _startView));
            _ctx.Trace.Emit(TraceKind.TimerStart, t, i, data: new Dictionary<string, object>
            {
                ["ms"] = TraceJson.R(wait),
                ["view"] = view
            });
            _queue.At(t + wait, tt => OnTimeout(i, view, tt));
        }

        private void Propose(int view, double t, string? carried)
        {
            var primary = view % _n;
            _ctx.Trace.Emit(TraceKind.LeaderElected, t, primary, data: new Dictionary<string, object>
            {
                ["view"] = view,
                ["primary"] = primary
            });
            if (!_ctx.Up(primary) || Silent(primary)) return;

            var parent = _ctx.Chain.Head;
            if (carried == null && Equivocator(primary))
            {
                var a = Register(_ctx.NewBlock(parent, primary, t, salt: $"v{view}a"), view);
                var b = Register(_ctx.NewBlock(parent, primary, t, salt: $"v{view}b"), view);
                _ctx.Metrics.Equivocations++;
                _ctx.Trace.Emit(TraceKind.Equivocation, t, primary, data: new Dictionary<string, object>
                {
                    ["view"] = view,
                    ["blocks"] = new[] { a.Short, b.Short }
                });
                var k = 0;
                for (var j = 0; j < _n; j++)
                {
                    if (j == primary) continue;
                    SendPrePrepare(primary, j, view, k++ % 2 == 0 ? a : b, t);
                }
                foreach (var block in new[] { a, b })
                {
                    Broadcast(primary, view, "prepare", block.Hash, t + 1);
                    Broadcast(primary, view, "commit", block.Hash, t + 1);
                }
                return;
            }

            var proposal = carried != null ? Proposals[carried] : Register(_ctx.NewBlock(parent, primary, t, salt: $"v{view}"), view);
            if (carried != null) _digestView[carried] = view;
            _ctx.Trace.Emit(TraceKind.BlockFound, t, primary, block: proposal.Short, data: new Dictionary<string, object>
            {
                ["view"] = view,
                ["h"] = proposal.Height,
                ["tx"] = proposal.TxCount,
                ["carried"] = carried != null
            });
            _accepted[(view, primary)] = proposal.Hash;
            for (var j = 0; j < _n; j++)
                if (j != primary) SendPrePrepare(primary, j, view, proposal, t);
        }

        private SimBlock Register(SimBlock block, int view)
        {
            Proposals[block.Hash] = block;
            _digestView[block.Hash] = view;
            if (!_viewDigests.TryGetValue(view, out var list)) _viewDigests[view] = list = new List<string>();
            list.Add(block.Hash);
            return block;
        }

        private void SendPrePrepare(int primary, int j, int view, SimBlock block, double t)
        {
            var d = _ctx.Send(primary, j, t, "pre-prepare", block.Short, new Dictionary<string, object> { ["view"] = view });
            if (d.Delivered) _queue.At(d.ArriveT, tt => OnPrePrepare(j, view, block.Hash, tt));
        }

        private void OnPrePrepare(int j, int view, string digest, double t)
        {
            if (!_ctx.Up(j) || _view[j] > view || _accepted.ContainsKey((view, j))) return;
            if (_view[j] < view)
            {
                _view[j] = view;
                StartTimer(j, view, t);
            }
            _accepted[(view, j)] = digest;
            if (Silent(j)) return;

            if (Equivocator(j))
            {
                foreach (var d in _viewDigests.GetValueOrDefault(view) ?? [digest])
                {
                    Broadcast(j, view, "prepare", d, t);
                    Broadcast(j, view, "commit", d, t + 1);
                }
                return;
            }
            Votes(_prepares, (view, j, digest)).Add(j);
            Broadcast(j, view, "prepare", digest, t);
            CheckPrepared(j, view, t);
        }

        private void Broadcast(int from, int view, string phase, string digest, double t)
        {
            var shortId = Proposals[digest].Short;
            for (var k = 0; k < _n; k++)
            {
                if (k == from) continue;
                var target = k;
                var d = _ctx.Send(from, target, t, phase, shortId, new Dictionary<string, object> { ["view"] = view });
                if (d.Delivered) _queue.At(d.ArriveT, tt => OnVote(target, from, view, phase, digest, tt));
            }
        }

        private void OnVote(int j, int from, int view, string phase, string digest, double t)
        {
            if (!_ctx.Up(j)) return;
            Votes(phase == "prepare" ? _prepares : _commits, (view, j, digest)).Add(from);
            if (phase == "prepare") CheckPrepared(j, view, t);
            else CheckCommitted(j, view, t);
        }

        private void CheckPrepared(int j, int view, double t)
        {
            if (_view[j] != view || _prepared.ContainsKey((view, j)) || !_accepted.TryGetValue((view, j), out var digest)) return;
            if (!_ctx.Honest(j)) return;
            var primary = view % _n;
            var have = _prepares.TryGetValue((view, j, digest), out var set) ? set.Count(x => x != primary) : 0;
            if (have < 2 * _f) return;

            _prepared[(view, j)] = digest;
            _ctx.Trace.Emit(TraceKind.Prepared, t, j, phase: "prepare", block: Proposals[digest].Short,
                data: new Dictionary<string, object> { ["have"] = have, ["need"] = 2 * _f, ["view"] = view });
            Votes(_commits, (view, j, digest)).Add(j);
            Broadcast(j, view, "commit", digest, t);
            CheckCommitted(j, view, t);
        }

        private void CheckCommitted(int j, int view, double t)
        {
            if (Committed[j] != null || !_ctx.Honest(j) || !_prepared.TryGetValue((view, j), out var digest)) return;
            var have = _commits.TryGetValue((view, j, digest), out var set) ? set.Count : 0;
            if (have < 2 * _f + 1) return;

            Committed[j] = digest;
            CommittedAt[j] = t;
            _ctx.Trace.Emit(TraceKind.Commit, t, j, phase: "commit", block: Proposals[digest].Short,
                data: new Dictionary<string, object> { ["have"] = have, ["need"] = 2 * _f + 1, ["view"] = view });
        }

        private void OnTimeout(int i, int view, double t)
        {
            if (!_ctx.Up(i) || !_ctx.Honest(i) || Committed[i] != null || _view[i] != view) return;

            if (HonestCommitCount >= _f + 1)
            {
                var decided = Enumerable.Range(0, _n)
                    .Where(x => _ctx.Honest(x) && Committed[x] != null)
                    .GroupBy(x => Committed[x]!)
                    .OrderByDescending(g => g.Count())
                    .First().Key;
                Committed[i] = decided;
                CommittedAt[i] = t;
                _ctx.Trace.Emit(TraceKind.Commit, t, i, phase: "commit", block: Proposals[decided].Short,
                    data: new Dictionary<string, object> { ["catchUp"] = true, ["view"] = view });
                return;
            }

            _ctx.Trace.Emit(TraceKind.TimerFire, t, i, data: new Dictionary<string, object> { ["view"] = view });
            if (ViewChanges >= _maxViewChanges || view - _startView >= _maxViewChanges) return;
            SendViewChange(i, view + 1, t);
        }

        private void SendViewChange(int i, int newView, double t)
        {
            if (!_sentViewChange.Add((i, newView))) return;
            var preparedDigest = _prepared
                .Where(kv => kv.Key.Node == i)
                .OrderByDescending(kv => kv.Key.View)
                .Select(kv => (kv.Key.View, kv.Value))
                .FirstOrDefault();

            _ctx.Trace.Emit(TraceKind.ViewChange, t, i, data: new Dictionary<string, object>
            {
                ["from"] = newView - 1,
                ["to"] = newView
            });
            _view[i] = newView;
            Votes(_viewVotes, (newView, i)).Add(i);
            if (preparedDigest.Value != null) Carried(newView).Add(preparedDigest);

            for (var k = 0; k < _n; k++)
            {
                if (k == i) continue;
                var target = k;
                var d = _ctx.Send(i, target, t, "view-change", data: new Dictionary<string, object> { ["view"] = newView });
                if (d.Delivered) _queue.At(d.ArriveT, tt => OnViewChange(target, i, newView, preparedDigest, tt));
            }
            StartTimer(i, newView, t);
            CheckNewView(i, newView, t);
        }

        private void OnViewChange(int j, int from, int newView, (int View, string Digest) prepared, double t)
        {
            if (!_ctx.Up(j)) return;
            Votes(_viewVotes, (newView, j)).Add(from);
            if (prepared.Digest != null && j == newView % _n) Carried(newView).Add(prepared);

            if (_ctx.Honest(j) && _view[j] < newView && _viewVotes[(newView, j)].Count >= _f + 1)
            {
                SendViewChange(j, newView, t);
            }
            CheckNewView(j, newView, t);
        }

        private void CheckNewView(int j, int newView, double t)
        {
            if (j != newView % _n || _newViewSent.Contains(newView) || !CanSend(j)) return;
            if (ViewChanges >= _maxViewChanges) return;
            var votes = _viewVotes.TryGetValue((newView, j), out var set) ? set.Count : 0;
            if (votes < 2 * _f + 1) return;

            _newViewSent.Add(newView);
            ViewChanges++;
            _ctx.Metrics.ViewChanges++;
            _view[j] = Math.Max(_view[j], newView);

            var carried = Carried(newView)
                .OrderByDescending(c => c.ViewPrepared)
                .Select(c => c.Digest)
                .FirstOrDefault();
            _ctx.Trace.Emit(TraceKind.NewView, t, j, block: carried != null ? Proposals[carried].Short : null,
                data: new Dictionary<string, object>
                {
                    ["view"] = newView,
                    ["votes"] = votes,
                    ["need"] = 2 * _f + 1
                });

            for (var k = 0; k < _n; k++)
            {
                if (k == j) continue;
                var target = k;
                var d = _ctx.Send(j, target, t, "new-view", data: new Dictionary<string, object> { ["view"] = newView });
                if (d.Delivered) _queue.At(d.ArriveT, tt => OnNewView(target, newView, tt));
            }
            Propose(newView, t + 0.5, carried);
        }

        private void OnNewView(int k, int newView, double t)
        {
            if (!_ctx.Up(k) || _view[k] >= newView) return;
            _view[k] = newView;
            StartTimer(k, newView, t);
        }

        private List<(int ViewPrepared, string Digest)> Carried(int view)
        {
            if (!_carried.TryGetValue(view, out var list)) _carried[view] = list = new List<(int, string)>();
            return list;
        }

        private static HashSet<int> Votes<TKey>(Dictionary<TKey, HashSet<int>> map, TKey key) where TKey : notnull
        {
            if (!map.TryGetValue(key, out var set)) map[key] = set = new HashSet<int>();
            return set;
        }
    }
}
