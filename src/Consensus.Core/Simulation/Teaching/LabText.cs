using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Consensus.Core.Simulation.Teaching;

/// <summary>
/// Fills a lab explanation from the moment it pauses on: {round}, {node}, {why} (the round
/// outcome's reason) and {d.key} from the event data, with {d.key:%} for a 0–1 fraction.
/// </summary>
public static partial class LabText
{
    [GeneratedRegex(@"\{(round|node|why|d\.(\w+)(:%)?)\}")]
    private static partial Regex Slot();

    public static string Fill(string text, long round, int? node, string? why, JsonElement? data) =>
        Slot().Replace(text, m => Resolve(m, round, node, why, data) ?? m.Value);

    public static IEnumerable<string> Unresolved(string text, long round, int? node, string? why, JsonElement? data) =>
        Slot().Matches(text).Where(m => Resolve(m, round, node, why, data) == null).Select(m => m.Value);

    private static string? Resolve(Match slot, long round, int? node, string? why, JsonElement? data)
    {
        switch (slot.Groups[1].Value)
        {
            case "round": return round.ToString(CultureInfo.InvariantCulture);
            case "node": return node is { } n ? $"Node {n + 1}" : null;
            case "why": return string.IsNullOrWhiteSpace(why) ? null : why;
        }
        if (data is not { ValueKind: JsonValueKind.Object } d || !d.TryGetProperty(slot.Groups[2].Value, out var value)) return null;
        return Format(value, slot.Groups[3].Success);
    }

    private static string Format(JsonElement value, bool percent) => value.ValueKind switch
    {
        JsonValueKind.Number when percent => (value.GetDouble() * 100).ToString("0", CultureInfo.InvariantCulture) + "%",
        JsonValueKind.Number => value.GetDouble().ToString("#,0.##", CultureInfo.InvariantCulture),
        JsonValueKind.String => value.GetString() ?? string.Empty,
        JsonValueKind.True => "yes",
        JsonValueKind.False => "no",
        JsonValueKind.Array => string.Join(", ", value.EnumerateArray().Select(v => Format(v, percent))),
        _ => value.GetRawText()
    };
}
