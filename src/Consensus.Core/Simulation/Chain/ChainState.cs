using System.Security.Cryptography;
using System.Text;
using Consensus.Core.Simulation.Trace;

namespace Consensus.Core.Simulation.Chain;

public sealed class SimBlock
{
    public required string Hash { get; init; }
    public string Header { get; init; } = string.Empty;
    public string? Parent { get; init; }
    public long Height { get; init; }
    public int? Proposer { get; init; }
    public long Round { get; init; }
    public double T { get; init; }
    public long Nonce { get; init; }
    public int Difficulty { get; init; }
    public int TxCount { get; init; }
    public string? MerkleRoot { get; init; }
    public bool Canonical { get; set; }
    public bool Final { get; set; }
    public double? FinalizedT { get; set; }
    public bool Orphan { get; set; }
    public bool Private { get; set; }
    public bool Reverted { get; set; }
    public Dictionary<string, object> Meta { get; } = new();

    public string Short => Hash[..8];

    public BlockInfo ToInfo() => new()
    {
        Id = Short,
        Parent = Parent?[..8],
        Height = Height,
        By = Proposer,
        T = T,
        Canonical = Canonical,
        Final = Final,
        Orphan = Orphan,
        Private = Private,
        Reverted = Reverted,
        Tx = TxCount
    };
}

/// <summary>
/// Block tree shared by all protocols: every block ever produced, each node's local
/// head, the canonical (global) head, orphan marking and finality. Protocols decide
/// fork choice; this class applies the decision and records what changed.
/// </summary>
public sealed class ChainState
{
    private readonly Dictionary<string, SimBlock> _blocks = new();
    private readonly Dictionary<string, List<string>> _children = new();
    private readonly string[] _localHeads;
    private readonly List<SimBlock> _added = new();
    private readonly HashSet<string> _changed = new();

    public SimBlock Genesis { get; }
    public SimBlock Head { get; private set; }
    public int NodeCount => _localHeads.Length;
    public int Count => _blocks.Count;

    public ChainState(int nodeCount, int seed, string protocol)
    {
        var header = $"genesis|{protocol}|{seed}|{nodeCount}";
        Genesis = new SimBlock
        {
            Hash = Sha256Hex($"{header}|0"),
            Header = header,
            Height = 0,
            Round = 0,
            T = 0,
            Canonical = true,
            Final = true,
            FinalizedT = 0
        };
        _blocks[Genesis.Hash] = Genesis;
        Head = Genesis;
        _localHeads = Enumerable.Repeat(Genesis.Hash, nodeCount).ToArray();
    }

    public SimBlock? Get(string? hash) => hash != null && _blocks.TryGetValue(hash, out var b) ? b : null;

    public SimBlock LocalHead(int node) => _blocks[_localHeads[node]];

    public void SetLocalHead(int node, string hash) => _localHeads[node] = hash;

    public string[] LocalHeadIds() => _localHeads.Select(h => h[..8]).ToArray();

    public IEnumerable<SimBlock> All => _blocks.Values;

    public bool HasSibling(SimBlock block) =>
        block.Parent != null && _children.TryGetValue(block.Parent, out var kids) && kids.Count > 1;

    public SimBlock Add(SimBlock block)
    {
        _blocks[block.Hash] = block;
        if (block.Parent != null)
        {
            if (!_children.TryGetValue(block.Parent, out var kids))
            {
                kids = new List<string>();
                _children[block.Parent] = kids;
            }
            kids.Add(block.Hash);
        }
        _added.Add(block);
        return block;
    }

    public bool IsAncestor(string ancestor, string descendant)
    {
        var cursor = Get(descendant);
        while (cursor != null)
        {
            if (cursor.Hash == ancestor) return true;
            cursor = Get(cursor.Parent);
        }
        return false;
    }

    public IEnumerable<SimBlock> PathToGenesis(string hash)
    {
        var cursor = Get(hash);
        while (cursor != null)
        {
            yield return cursor;
            cursor = Get(cursor.Parent);
        }
    }

    public SimBlock CommonAncestor(string a, string b)
    {
        var seen = PathToGenesis(a).Select(x => x.Hash).ToHashSet();
        return PathToGenesis(b).FirstOrDefault(x => seen.Contains(x.Hash)) ?? Genesis;
    }

    /// <summary>
    /// Moves the canonical head. Returns blocks that left the canonical chain (a reorg
    /// when non-empty) and blocks that joined it.
    /// </summary>
    public (List<SimBlock> Left, List<SimBlock> Joined) SetCanonicalHead(string hash)
    {
        var left = new List<SimBlock>();
        var joined = new List<SimBlock>();
        if (hash == Head.Hash) return (left, joined);

        var target = _blocks[hash];
        var fork = CommonAncestor(Head.Hash, hash);

        foreach (var b in PathToGenesis(Head.Hash).TakeWhile(b => b.Hash != fork.Hash))
        {
            b.Canonical = false;
            _changed.Add(b.Hash);
            left.Add(b);
        }
        foreach (var b in PathToGenesis(hash).TakeWhile(b => b.Hash != fork.Hash))
        {
            if (!b.Canonical)
            {
                b.Canonical = true;
                b.Orphan = false;
                _changed.Add(b.Hash);
            }
            joined.Add(b);
        }
        joined.Reverse();
        Head = target;
        return (left, joined);
    }

    /// <summary>Non-canonical public blocks strictly below the head can no longer win.</summary>
    public List<SimBlock> MarkOrphans()
    {
        var orphaned = new List<SimBlock>();
        foreach (var b in _blocks.Values)
        {
            if (b.Canonical || b.Orphan || b.Private || b.Height >= Head.Height) continue;
            b.Orphan = true;
            _changed.Add(b.Hash);
            orphaned.Add(b);
        }
        orphaned.Sort((x, y) => x.Height != y.Height ? x.Height.CompareTo(y.Height) : string.CompareOrdinal(x.Hash, y.Hash));
        return orphaned;
    }

    /// <summary>Marks a canonical block and all its ancestors final.</summary>
    public List<SimBlock> FinalizeUpTo(string hash, double t)
    {
        var newlyFinal = new List<SimBlock>();
        foreach (var b in PathToGenesis(hash))
        {
            if (b.Final) break;
            b.Final = true;
            b.FinalizedT = t;
            _changed.Add(b.Hash);
            newlyFinal.Add(b);
        }
        newlyFinal.Reverse();
        return newlyFinal;
    }

    public SimBlock? LastFinal() => PathToGenesis(Head.Hash).FirstOrDefault(b => b.Final);

    public (List<SimBlock> Added, List<SimBlock> Changed) DrainChanges()
    {
        var added = _added.ToList();
        var addedSet = added.Select(b => b.Hash).ToHashSet();
        var changed = _changed.Where(h => !addedSet.Contains(h)).Select(h => _blocks[h]).ToList();
        _added.Clear();
        _changed.Clear();
        return (added, changed);
    }

    /// <summary>The last <paramref name="window"/> canonical blocks plus any side branches in range.</summary>
    public List<BlockInfo> Recent(int window)
    {
        var canonical = PathToGenesis(Head.Hash).Take(window).ToList();
        var minHeight = canonical.Count > 0 ? canonical[^1].Height : 0;
        var side = _blocks.Values
            .Where(b => !b.Canonical && b.Height >= minHeight)
            .OrderBy(b => b.Height).ThenBy(b => b.Hash, StringComparer.Ordinal)
            .Take(window);
        return canonical.AsEnumerable().Reverse().Concat(side).Select(b => b.ToInfo()).ToList();
    }

    public static string Sha256Hex(string input) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();
}
