using System.Globalization;
using System.Text.Json;

namespace Consensus.Web.Services;

public static class ObservedMetricValues
{
    public static double? Read(IReadOnlyDictionary<string, object>? values, string key)
    {
        if (values == null || !values.TryGetValue(key, out var raw)) return null;
        if (key.StartsWith("finalityLag", StringComparison.Ordinal) && !(Read(values, "finalizedHeight") > 0)) return null;
        if (key.StartsWith("commitLatency", StringComparison.Ordinal) && !(Read(values, "successfulRounds") > 0)) return null;
        if (key is "messagesPerBlock" or "avgBlockTimeMs" or "leaderGini" or "leaderEntropy" && !(Read(values, "blocks") > 0)) return null;
        var text = raw is JsonElement element
            ? element.ValueKind is JsonValueKind.Number or JsonValueKind.String ? element.ToString() : null
            : Convert.ToString(raw, CultureInfo.InvariantCulture);
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;
    }

    public static string Format(IReadOnlyDictionary<string, object>? values, string key, string unit = "")
    {
        var value = Read(values, key);
        return value.HasValue ? unit == "%" ? value.Value.ToString("P1", CultureInfo.InvariantCulture)
            : value.Value.ToString("0.###", CultureInfo.InvariantCulture) + (unit.Length == 0 ? "" : " " + unit) : "Unavailable";
    }
}
