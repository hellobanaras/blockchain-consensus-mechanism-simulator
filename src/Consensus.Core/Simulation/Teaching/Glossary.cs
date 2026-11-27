using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Consensus.Core.Simulation.Teaching;

public sealed record GlossaryTerm
{
    public string Id { get; init; } = "";
    public string Term { get; init; } = "";
    public string Topic { get; init; } = "";
    public string Short { get; init; } = "";
    public string? Long { get; init; }

    /// <summary>Phrases linked automatically in captions and coach text; an "s" or "es" plural also matches.</summary>
    public string[] Match { get; init; } = [];

    /// <summary>Protocols whose text may link this term automatically; empty means any.</summary>
    public string[] In { get; init; } = [];

    public string[] See { get; init; } = [];
    public string? Lab { get; init; }
    public string? Learn { get; init; }

    public bool AppliesTo(string? protocol) =>
        In.Length == 0 || (protocol != null && In.Contains(protocol, StringComparer.OrdinalIgnoreCase));
}

public sealed record GlossarySegment(string Text, GlossaryTerm? Term);

/// <summary>
/// The terms behind the glossary page and its tooltips. <see cref="Link"/> must find the same
/// terms as <c>wwwroot/js/glossary.js</c> does in theatre captions: longest phrase first, whole
/// words only, each term once, at most <c>max</c> links per text.
/// </summary>
public sealed class Glossary
{
    public static readonly string[] Protocols = ["PoW", "PoS", "DPoS", "PBFT", "PoET"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly Dictionary<string, GlossaryTerm> byId;
    private readonly ConcurrentDictionary<string, Linker> linkers = new(StringComparer.OrdinalIgnoreCase);

    public Glossary(IEnumerable<GlossaryTerm> terms)
    {
        Terms = terms.ToList();
        byId = new Dictionary<string, GlossaryTerm>(StringComparer.OrdinalIgnoreCase);
        foreach (var term in Terms) byId.TryAdd(term.Id, term);
    }

    public IReadOnlyList<GlossaryTerm> Terms { get; }

    public static Glossary Parse(string json) =>
        new(JsonSerializer.Deserialize<GlossaryFile>(json, Json)?.Terms ?? []);

    public GlossaryTerm? Find(string id) => byId.GetValueOrDefault(id);

    public IEnumerable<string> Validate()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var term in Terms)
        {
            var at = $"term '{term.Id}'";
            if (!Regex.IsMatch(term.Id, "^[a-z0-9]+(-[a-z0-9]+)*$")) yield return $"{at}: id must be lower-case words joined by hyphens";
            if (!seen.Add(term.Id)) yield return $"{at}: duplicate id";
            if (string.IsNullOrWhiteSpace(term.Term)) yield return $"{at}: missing term";
            if (string.IsNullOrWhiteSpace(term.Topic)) yield return $"{at}: missing topic";
            if (string.IsNullOrWhiteSpace(term.Short)) yield return $"{at}: missing short definition";
            else if (term.Short.Length > 220) yield return $"{at}: short definition is {term.Short.Length} characters (max 220)";
            foreach (var see in term.See)
                if (see == term.Id || !byId.ContainsKey(see)) yield return $"{at}: see-also '{see}' is not another term";
            foreach (var protocol in term.In)
                if (!Protocols.Contains(protocol)) yield return $"{at}: unknown protocol '{protocol}'";
            if (term.Match.Any(string.IsNullOrWhiteSpace)) yield return $"{at}: empty match phrase";
        }

        var phrases = Terms.SelectMany(t => t.Match.Select(p => (Phrase: p.Trim().ToLowerInvariant(), Term: t)));
        foreach (var group in phrases.GroupBy(p => p.Phrase))
        {
            var owners = group.Select(p => p.Term).Distinct().ToList();
            for (var i = 0; i < owners.Count; i++)
                for (var j = i + 1; j < owners.Count; j++)
                    if (Overlap(owners[i], owners[j]))
                        yield return $"phrase '{group.Key}' links both '{owners[i].Id}' and '{owners[j].Id}'";
        }
    }

    public IEnumerable<GlossarySegment> Link(string? text, string? protocol, int max = 4)
    {
        if (string.IsNullOrEmpty(text)) yield break;
        var linker = linkers.GetOrAdd(protocol ?? "", Build);
        if (linker.Pattern == null)
        {
            yield return new(text, null);
            yield break;
        }

        var linked = new HashSet<string>();
        var at = 0;
        foreach (Match match in linker.Pattern.Matches(text))
        {
            var term = linker.ByPhrase[match.Groups[1].Value];
            if (linked.Count >= max || !linked.Add(term.Id)) continue;
            if (match.Index > at) yield return new(text[at..match.Index], null);
            yield return new(match.Value, term);
            at = match.Index + match.Length;
        }
        if (at < text.Length) yield return new(text[at..], null);
    }

    private Linker Build(string protocol)
    {
        var byPhrase = new Dictionary<string, GlossaryTerm>(StringComparer.OrdinalIgnoreCase);
        foreach (var term in Terms.Where(t => t.AppliesTo(protocol.Length == 0 ? null : protocol)))
            foreach (var phrase in term.Match)
                byPhrase.TryAdd(phrase.Trim(), term);
        if (byPhrase.Count == 0) return new(null, byPhrase);

        var alternatives = string.Join('|', byPhrase.Keys.OrderByDescending(p => p.Length).Select(Regex.Escape));
        var pattern = new Regex($"(?<![A-Za-z0-9_-])({alternatives})(?:e?s)?(?![A-Za-z0-9_-])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return new(pattern, byPhrase);
    }

    private static bool Overlap(GlossaryTerm a, GlossaryTerm b) =>
        a.In.Length == 0 || b.In.Length == 0 || a.In.Intersect(b.In, StringComparer.OrdinalIgnoreCase).Any();

    private sealed record Linker(Regex? Pattern, Dictionary<string, GlossaryTerm> ByPhrase);

    private sealed record GlossaryFile(List<GlossaryTerm> Terms);
}
