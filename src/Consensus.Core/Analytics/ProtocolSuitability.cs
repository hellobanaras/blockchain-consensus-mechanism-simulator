using System.Globalization;
using Microsoft.VisualBasic.FileIO;

namespace Consensus.Core.Analytics;

public enum SuitabilityPreset { HighThroughputLedger, PermissionedBft, FlCoordination }

public sealed record SuitabilityAxis(string Key, double Weight, double EffectiveWeight, double? RawValue, double? Normalized);
public sealed record SuitabilityScore(string Protocol, SuitabilityPreset Preset, double? Total,
    double EvidenceCoverage, IReadOnlyList<SuitabilityAxis> Axes);

public static class ProtocolSuitability
{
    private static readonly (string Key, string Column, bool Higher, bool Positive)[] Metrics =
    [
        ("throughput", "throughputTpsMean", true, false),
        ("finality", "finalityLagP95Mean", false, true),
        ("success", "successRateMean", true, false),
        ("messages", "messagesPerBlockMean", false, false),
        ("flCoordination", "flCoordinationMsMean", false, true)
    ];

    public static IReadOnlyList<SuitabilityScore> ScoreFromCsvRows(
        IEnumerable<Dictionary<string, string>> rows, SuitabilityPreset preset)
    {
        var list = rows.Where(r => r.TryGetValue("protocol", out var p) && !string.IsNullOrWhiteSpace(p)).ToList();
        if (list.Count == 0) return Array.Empty<SuitabilityScore>();
        var weights = PresetWeights(preset);
        var values = Metrics.Select(metric => list.Select(row => Parse(row, metric.Column, metric.Positive)).ToArray()).ToArray();
        // Every candidate uses the same measured axes; missing evidence cannot improve a rank.
        var eligible = values.Select(axis => axis.All(v => v.HasValue)).ToArray();
        var coverage = weights.Where((_, i) => eligible[i]).Sum();
        var scores = new List<SuitabilityScore>();
        for (var row = 0; row < list.Count; row++)
        {
            var axes = Metrics.Select((metric, i) => new SuitabilityAxis(metric.Key, weights[i],
                eligible[i] && coverage > 0 ? weights[i] / coverage : 0, values[i][row],
                eligible[i] ? Normalize(values[i][row]!.Value, values[i].Select(v => v!.Value).ToArray(), metric.Higher) : null)).ToList();
            double? total = coverage > 0 ? axes.Sum(a => a.EffectiveWeight * (a.Normalized ?? 0)) : null;
            scores.Add(new SuitabilityScore(list[row]["protocol"], preset, total, coverage, axes));
        }
        return scores.OrderByDescending(s => s.Total).ThenBy(s => s.Protocol, StringComparer.Ordinal).ToList();
    }

    public static IReadOnlyList<Dictionary<string, string>> ParseSummaryCsv(string csv)
    {
        using var parser = new TextFieldParser(new StringReader(csv)) { TextFieldType = FieldType.Delimited, HasFieldsEnclosedInQuotes = true };
        parser.SetDelimiters(",");
        var headers = parser.ReadFields();
        if (headers == null) return Array.Empty<Dictionary<string, string>>();
        var rows = new List<Dictionary<string, string>>();
        while (!parser.EndOfData)
        {
            var cols = parser.ReadFields();
            if (cols == null) continue;
            if (cols.Length != headers.Length) throw new FormatException("Experiment CSV row does not match its header.");
            rows.Add(headers.Select((header, i) => (header, value: cols[i]))
                .ToDictionary(x => x.header, x => x.value, StringComparer.OrdinalIgnoreCase));
        }
        return rows;
    }

    private static double[] PresetWeights(SuitabilityPreset preset) => preset switch
    {
        SuitabilityPreset.HighThroughputLedger => [0.35, 0.15, 0.20, 0.20, 0.10],
        SuitabilityPreset.PermissionedBft => [0.15, 0.30, 0.30, 0.15, 0.10],
        SuitabilityPreset.FlCoordination => [0.15, 0.15, 0.20, 0.15, 0.35],
        _ => throw new ArgumentOutOfRangeException(nameof(preset))
    };

    private static double? Parse(Dictionary<string, string> row, string key, bool positive) =>
        row.TryGetValue(key, out var value)
        && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
        && double.IsFinite(number) && (positive ? number > 0 : number >= 0)
        && (key != "successRateMean" || number <= 1) ? number : null;

    private static double Normalize(double value, IReadOnlyList<double> values, bool higher)
    {
        var min = values.Min();
        var max = values.Max();
        if (max == min) return higher && max == 0 ? 0 : 1;
        return higher ? (value - min) / (max - min) : (max - value) / (max - min);
    }
}
