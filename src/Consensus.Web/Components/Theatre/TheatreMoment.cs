using System.Text.Json;

namespace Consensus.Web.Components.Theatre;

/// <summary>A trace event the playhead passed while a <c>watch</c> spec was armed.</summary>
public sealed record TheatreMoment(string? Id, long R, double T, int? N, string K, JsonElement? D, bool? Ok, string? Why);
