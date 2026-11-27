using Consensus.Core.Simulation.Teaching;

namespace Consensus.Core.Tests;

public class HashChainModelTests
{
    private static HashChainModel Chain() => new("Alice pays Bob 5", "Bob pays Carol 2", "Carol pays Dan 1");

    [Fact]
    public void HashIsSha256HexOfTheBlockFields()
    {
        var hash = HashChainModel.Hash(1, HashChainModel.Genesis, "Alice pays Bob 5", 0);
        Assert.Matches("^[0-9a-f]{64}$", hash);
        Assert.Equal(hash, HashChainModel.Hash(1, HashChainModel.Genesis, "Alice pays Bob 5", 0));

        var edited = HashChainModel.Hash(1, HashChainModel.Genesis, "Alice pays Bob 6", 0);
        Assert.True(hash.Zip(edited).Count(p => p.First != p.Second) > 40, "one character should change most of the hash");
    }

    [Fact]
    public void MiningFindsTheFirstNonceThatMeetsTheTarget()
    {
        var chain = Chain();
        var block = chain.Blocks[0];
        var (nonce, tries) = chain.Mine(block);

        Assert.Equal(nonce + 1, tries);
        for (long n = 0; n < nonce; n++) Assert.False(chain.Meets(HashChainModel.Hash(1, block.Prev, block.Data, n)));
        block.Nonce = nonce;
        chain.Recompute();
        Assert.True(chain.IsValid(block));
        Assert.StartsWith("000", block.Hash);
        Assert.Equal(block.Hash, chain.Blocks[1].Prev);
    }

    [Fact]
    public void EditingAMinedBlockBreaksEveryBlockAfterItUntilRemined()
    {
        var chain = Chain();
        foreach (var block in chain.Blocks)
        {
            block.Nonce = chain.Mine(block).Nonce;
            chain.Recompute();
        }
        Assert.All(chain.Blocks, b => Assert.True(chain.IsValid(b)));

        chain.Blocks[0].Data = "Alice pays Bob 500";
        chain.Recompute();
        Assert.All(chain.Blocks, b => Assert.False(chain.IsValid(b)));

        chain.Blocks[2].Nonce = chain.Mine(chain.Blocks[2]).Nonce;
        chain.Recompute();
        Assert.True(chain.IsValid(chain.Blocks[2]));
        chain.Blocks[0].Nonce = chain.Mine(chain.Blocks[0]).Nonce;
        chain.Recompute();
        Assert.False(chain.IsValid(chain.Blocks[2]));

        foreach (var block in chain.Blocks.Skip(1))
        {
            block.Nonce = chain.Mine(block).Nonce;
            chain.Recompute();
        }
        Assert.All(chain.Blocks, b => Assert.True(chain.IsValid(b)));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void DifficultyIsTheNumberOfLeadingZeros(int difficulty)
    {
        var chain = Chain();
        chain.Difficulty = difficulty;
        var block = chain.Blocks[0];
        block.Nonce = chain.Mine(block).Nonce;
        chain.Recompute();
        Assert.StartsWith(new string('0', difficulty), block.Hash);
        Assert.Equal(Math.Pow(16, difficulty), chain.ExpectedTries);
    }
}
