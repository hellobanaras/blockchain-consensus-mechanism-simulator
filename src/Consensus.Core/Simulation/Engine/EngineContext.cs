using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Consensus.Core.Simulation.Chain;
using Consensus.Core.Simulation.Network;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Core.Simulation.Engine;

/// <summary>Everything a protocol may touch while planning a round.</summary>
public sealed class EngineContext
{
    private readonly List<SimNode> _nodes;

    internal EngineContext(EngineConfig config, List<SimNode> nodes, NetworkModel network, ChainState chain, Random rng)
    {
        Config = config;
        _nodes = nodes;
        Network = network;
        Chain = chain;
        Rng = rng;
    }

    public EngineConfig Config { get; }
    public IReadOnlyList<SimNode> Nodes => _nodes;
    public NetworkModel Network { get; }
    public ChainState Chain { get; }
    public Random Rng { get; }
    public EngineMetrics Metrics { get; } = new();
    public TraceRecorder Trace { get; } = new();
    public PolicySet Policies { get; internal set; } = null!;
    public bool ProbabilisticFinality { get; internal set; }
    public long Round { get; internal set; }
    public double RoundStartT { get; internal set; }
    public double Now { get; internal set; }
    public double RoundEnd { get; set; }
    public RoundOutcome Outcome { get; internal set; } = new();

    public int N => _nodes.Count;
    public double P(string key) => Policies[key];
    public bool Up(int i) => !_nodes[i].Down;
    public bool Honest(int i) => !_nodes[i].Byzantine;
    public string Behavior(int i) => _nodes[i].Byzantine ? _nodes[i].Behavior : "honest";

    public double Exponential(double meanMs) => -Math.Log(1 - Rng.NextDouble()) * meanMs;

    public Delivery Send(int from, int to, double t, string phase, string? block = null, Dictionary<string, object>? data = null)
    {
        var delivery = Network.Route(from, to, t);
        Metrics.Messages++;
        Outcome.Messages++;
        if (delivery.Delivered)
        {
            Trace.Emit(TraceKind.MsgSend, t, from, to, phase, delivery.ArriveT, block, data);
        }
        else
        {
            var dropData = data != null ? new Dictionary<string, object>(data) : new Dictionary<string, object>();
            dropData["drop"] = TraceJson.R(delivery.DropFraction);
            Trace.Emit(TraceKind.MsgSend, t, from, to, phase, delivery.DropT, block, dropData);
            Trace.Emit(TraceKind.MsgDrop, delivery.DropT, to, from, phase, block: block);
        }
        return delivery;
    }

    public List<(int From, int To, double SendT, double ArriveT)> Gossip(int source, double t, string phase, string? block,
        Func<int, bool>? relays = null, Dictionary<string, object>? data = null)
    {
        var tree = Network.Flood(source, t, relays);
        foreach (var (from, to, sendT, arriveT) in tree)
        {
            Trace.Emit(TraceKind.MsgSend, sendT, from, to, phase, arriveT, block, data);
        }
        Metrics.Messages += tree.Count;
        Outcome.Messages += tree.Count;
        return tree;
    }

    public void Note(double t, string text, int? node = null) =>
        Trace.Emit(TraceKind.Note, t, node, data: new Dictionary<string, object> { ["text"] = text });

    /// <summary>
    /// Builds a block with a real Merkle root and SHA-256 header hash. With
    /// <paramref name="zeros"/> &gt; 0 it searches nonces until the hash starts with that
    /// many hex zeros, which is the work shown on stage.
    /// </summary>
    public SimBlock NewBlock(SimBlock parent, int? proposer, double t, int zeros = 0, string salt = "", int? txCount = null)
    {
        var height = parent.Height + 1;
        var tx = txCount ?? Math.Max(0, (int)Math.Round(Config.TxPerBlock * (0.8 + 0.4 * Rng.NextDouble())));
        var key = $"{parent.Hash[..16]}:{height}:{proposer?.ToString(CultureInfo.InvariantCulture) ?? "-"}:{Round}:{salt}";
        var merkle = MerkleRoot(key, tx);
        var header = string.Join('|',
            parent.Hash, height.ToString(CultureInfo.InvariantCulture),
            proposer?.ToString(CultureInfo.InvariantCulture) ?? "-", Round.ToString(CultureInfo.InvariantCulture),
            TraceJson.R(t).ToString("F1", CultureInfo.InvariantCulture), merkle, salt);

        var (nonce, hash) = zeros > 0
            ? Mine(header, zeros, Rng.Next(0, 1 << 20))
            : (0L, ChainState.Sha256Hex($"{header}|0"));

        EmitTxArrivals(proposer, parent.T, t, tx);

        return new SimBlock
        {
            Hash = hash,
            Header = header,
            Parent = parent.Hash,
            Height = height,
            Proposer = proposer,
            Round = Round,
            T = TraceJson.R(t),
            Nonce = nonce,
            Difficulty = zeros,
            TxCount = tx,
            MerkleRoot = merkle
        };
    }

    private void EmitTxArrivals(int? node, double fromT, double toT, int txCount)
    {
        if (txCount <= 0) return;
        fromT = Math.Max(fromT, RoundStartT);
        var span = Math.Max(toT - fromT, 1);
        var shown = Math.Min(txCount, 8);
        for (var i = 0; i < shown; i++)
        {
            var at = TraceJson.R(fromT + span * (i + 1) / (shown + 1));
            Trace.Emit(TraceKind.TxArrive, at, node, data: new Dictionary<string, object>
            {
                ["n"] = i + 1,
                ["total"] = txCount,
                ["pending"] = txCount - i - 1
            });
        }
    }

    public static string MerkleRoot(string key, int txCount)
    {
        if (txCount <= 0) return ChainState.Sha256Hex($"empty|{key}");
        var level = new List<string>(txCount);
        for (var i = 0; i < txCount; i++) level.Add(ChainState.Sha256Hex($"tx|{key}|{i}"));
        while (level.Count > 1)
        {
            var next = new List<string>((level.Count + 1) / 2);
            for (var i = 0; i < level.Count; i += 2)
            {
                var right = i + 1 < level.Count ? level[i + 1] : level[i];
                next.Add(ChainState.Sha256Hex(level[i] + right));
            }
            level = next;
        }
        return level[0];
    }

    public static (long Nonce, string Hash) Mine(string header, int zeros, long startNonce, int maxAttempts = 1 << 24)
    {
        var prefix = Encoding.UTF8.GetBytes(header + "|");
        var buffer = new byte[prefix.Length + 24];
        prefix.CopyTo(buffer, 0);
        Span<byte> digest = stackalloc byte[32];
        var nonce = startNonce;
        for (var attempt = 0; attempt < maxAttempts; attempt++, nonce++)
        {
            Utf8Formatter.TryFormat(nonce, buffer.AsSpan(prefix.Length), out var written);
            SHA256.HashData(buffer.AsSpan(0, prefix.Length + written), digest);
            if (LeadingZeroNibbles(digest) >= zeros) break;
        }
        return (nonce, Convert.ToHexString(digest).ToLowerInvariant());
    }

    private static int LeadingZeroNibbles(ReadOnlySpan<byte> digest)
    {
        var count = 0;
        foreach (var b in digest)
        {
            if (b == 0) { count += 2; continue; }
            if (b < 0x10) count++;
            break;
        }
        return count;
    }

    /// <summary>
    /// Shared longest-chain rule: a node adopts a block when it extends a strictly
    /// longer chain than its current head. Ties keep the first block seen.
    /// </summary>
    public bool OfferBlock(int node, SimBlock block)
    {
        if (block.Private) return false;
        var head = Chain.LocalHead(node);
        if (block.Height <= head.Height) return false;
        Chain.SetLocalHead(node, block.Hash);
        return true;
    }

    /// <summary>
    /// Picks the global canonical head for longest-chain protocols: tallest public
    /// block, then the one most live nodes hold, then the earliest. Emits reorg and
    /// orphan events.
    /// </summary>
    public void ResolveLongestChain(double t, SimBlock? mustDescendFrom = null)
    {
        var counts = new Dictionary<string, int>();
        for (var i = 0; i < N; i++)
        {
            if (_nodes[i].Down) continue;
            var h = Chain.LocalHead(i).Hash;
            counts[h] = counts.GetValueOrDefault(h) + 1;
        }

        var candidates = Chain.All.Where(b => !b.Private && !b.Orphan
            && (mustDescendFrom == null || b.Height >= mustDescendFrom.Height && Chain.IsAncestor(mustDescendFrom.Hash, b.Hash)))
            .ToList();
        if (candidates.Count == 0) return;
        var maxHeight = candidates.Max(b => b.Height);
        var best = candidates
            .Where(b => b.Height == maxHeight)
            .OrderByDescending(b => counts.GetValueOrDefault(b.Hash))
            .ThenBy(b => b.T)
            .ThenBy(b => b.Hash, StringComparer.Ordinal)
            .First();

        ApplyCanonical(best, t);
    }

    public void ApplyCanonical(SimBlock best, double t)
    {
        var previous = Chain.Head;
        var (left, _) = Chain.SetCanonicalHead(best.Hash);
        if (left.Count > 0)
        {
            var reverted = left.Where(b => b.Final).ToList();
            foreach (var b in reverted)
            {
                b.Final = false;
                b.FinalizedT = null;
                b.Reverted = true;
            }
            Metrics.Reorgs++;
            Metrics.ReorgDepths.Add(left.Count);
            var data = new Dictionary<string, object>
            {
                ["depth"] = left.Count,
                ["from"] = previous.Short,
                ["to"] = best.Short,
                ["dropped"] = left.Select(b => b.Short).ToArray()
            };
            if (reverted.Count > 0) data["revertedSettled"] = reverted.Select(b => b.Short).ToArray();
            Trace.Emit(TraceKind.Reorg, t, best.Proposer, block: best.Short, data: data);

            if (reverted.Count > 0 && ProbabilisticFinality)
            {
                Metrics.SettledReverted += reverted.Count;
            }
            else if (reverted.Count > 0)
            {
                Metrics.SafetyViolations++;
                Trace.Emit(TraceKind.SafetyViolation, t, best.Proposer, block: best.Short, data: new Dictionary<string, object>
                {
                    ["a"] = reverted[0].Short,
                    ["b"] = best.Short,
                    ["reverted"] = reverted.Count
                });
            }
        }

        foreach (var orphan in Chain.MarkOrphans())
        {
            Metrics.Orphans++;
            Trace.Emit(TraceKind.Orphan, t, orphan.Proposer, block: orphan.Short,
                data: new Dictionary<string, object> { ["h"] = orphan.Height });
        }
    }
}
