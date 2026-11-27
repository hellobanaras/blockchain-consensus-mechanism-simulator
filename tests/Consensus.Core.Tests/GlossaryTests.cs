using System.Text.RegularExpressions;
using Consensus.Core.Simulation.Teaching;

namespace Consensus.Core.Tests;

public class GlossaryTests
{
    private static readonly string Web = FindWeb();
    private static readonly Glossary Glossary = Glossary.Parse(File.ReadAllText(Path.Combine(Web, "wwwroot", "learning", "glossary.json")));

    [Fact]
    public void GlossaryIsValidAndCoversTheCourse()
    {
        Assert.Empty(Glossary.Validate());
        Assert.True(Glossary.Terms.Count >= 60, $"{Glossary.Terms.Count} terms");
        Assert.All(Glossary.Protocols, p => Assert.Contains(Glossary.Terms, t => t.In.Contains(p) || t.Topic.Contains(p) || t.Learn == p.ToLowerInvariant()));
    }

    [Fact]
    public void LabAndTutorialLinksResolve()
    {
        var labs = Directory.GetFiles(Path.Combine(Web, "wwwroot", "labs"), "*.json").Select(Path.GetFileNameWithoutExtension).Append("hash-chain").ToHashSet();
        var tutorials = Directory.GetFiles(Path.Combine(Web, "Components", "Pages", "Learn"), "*.razor")
            .Select(f => Path.GetFileNameWithoutExtension(f).ToLowerInvariant()).ToHashSet();
        foreach (var term in Glossary.Terms)
        {
            if (term.Lab != null) Assert.True(labs.Contains(term.Lab), $"{term.Id}: no lab '{term.Lab}'");
            if (term.Learn != null) Assert.True(tutorials.Contains(term.Learn), $"{term.Id}: no tutorial '{term.Learn}'");
        }
    }

    [Fact]
    public void EveryTermTagNamesAGlossaryTerm()
    {
        var tags = Directory.GetFiles(Path.Combine(Web, "Components"), "*.razor", SearchOption.AllDirectories)
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), "<Term Id=\"([^\"@][^\"]*)\"").Select(m => (File: Path.GetFileName(f), Id: m.Groups[1].Value)))
            .ToList();
        Assert.NotEmpty(tags);
        Assert.All(tags, tag => Assert.True(Glossary.Find(tag.Id) != null, $"{tag.File}: <Term Id=\"{tag.Id}\"> is not in the glossary"));
    }

    [Theory]
    [InlineData("PBFT", "Backups that accepted the proposal broadcast PREPARE to all replicas.", "primary,prepare,replica")]
    [InlineData("PBFT", "Node 1 sends PRE-PREPARE to every replica, then PREPARE follows.", "pre-prepare,replica,prepare")]
    [InlineData("PBFT", "Node 2 commits #4: 5 COMMITs (needs 2f + 1 = 5).", "commit,quorum")]
    [InlineData("PoW", "The primary view of a fork, then another fork.", "fork")]
    [InlineData("DPoS", "Election: Node 3 voted out; the witnesses rotate.", "election,witness")]
    [InlineData("PoW", "Witnesses and stake mean nothing here; hash power does.", "hash-power")]
    [InlineData(null, "A fork, a reorg, an orphan, a nonce, then finality.", "fork,reorg,orphan,nonce")]
    public void LinkFindsWholeWordsOnceLongestFirstWithinScope(string? protocol, string text, string expected)
    {
        var segments = Glossary.Link(text, protocol).ToList();
        Assert.Equal(text, string.Concat(segments.Select(s => s.Text)));
        Assert.Equal(expected, string.Join(',', segments.Where(s => s.Term != null).Select(s => s.Term!.Id)));
    }

    private static string FindWeb()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var web = Path.Combine(dir.FullName, "src", "Consensus.Web");
            if (Directory.Exists(Path.Combine(web, "wwwroot"))) return web;
        }
        throw new DirectoryNotFoundException("src/Consensus.Web was not found above the test output");
    }
}
