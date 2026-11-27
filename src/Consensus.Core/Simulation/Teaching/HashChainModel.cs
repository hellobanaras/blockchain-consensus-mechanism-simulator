using System.Security.Cryptography;
using System.Text;

namespace Consensus.Core.Simulation.Teaching;

/// <summary>
/// The hash-chain lab's chain: each block hashes "number|prev|data|nonce" with SHA-256 and
/// takes its prev from the block before it, so an edit anywhere changes every hash after it.
/// A block is valid when its hash starts with <see cref="Difficulty"/> zeros.
/// </summary>
public sealed class HashChainModel
{
    public static readonly string Genesis = new('0', 64);

    public HashChainModel(params string[] data)
    {
        for (var i = 0; i < data.Length; i++) Blocks.Add(new ChainBlock(i + 1, data[i]));
        Recompute();
    }

    public int Difficulty { get; set; } = 3;
    public List<ChainBlock> Blocks { get; } = [];

    public double ExpectedTries => Math.Pow(16, Difficulty);

    public static string Hash(int number, string prev, string data, long nonce) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{number}|{prev}|{data}|{nonce}")));

    public bool Meets(string hash) => hash.Length >= Difficulty && !hash.AsSpan(0, Difficulty).ContainsAnyExcept('0');

    public bool IsValid(ChainBlock block) => Meets(block.Hash);

    public void Recompute()
    {
        var prev = Genesis;
        foreach (var block in Blocks)
        {
            block.Prev = prev;
            block.Hash = Hash(block.Number, prev, block.Data, block.Nonce);
            prev = block.Hash;
        }
    }

    /// <summary>Tries nonces from 0 against the block's current prev until the hash meets the difficulty.</summary>
    public (long Nonce, long Tries) Mine(ChainBlock block, CancellationToken cancellation = default)
    {
        for (long nonce = 0; ; nonce++)
        {
            if ((nonce & 0xFFF) == 0) cancellation.ThrowIfCancellationRequested();
            if (Meets(Hash(block.Number, block.Prev, block.Data, nonce))) return (nonce, nonce + 1);
        }
    }
}

public sealed class ChainBlock(int number, string data)
{
    public int Number { get; } = number;
    public string Data { get; set; } = data;
    public long Nonce { get; set; }
    public string Prev { get; set; } = HashChainModel.Genesis;
    public string Hash { get; set; } = string.Empty;
}
