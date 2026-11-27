using System.Text.Json;
using Microsoft.JSInterop;

namespace Consensus.Web.Services;

public sealed record LabProgress(int Score, int Of, DateTimeOffset At);

/// <summary>
/// Completed labs, kept in the learner's browser (localStorage) so progress needs no account
/// changes and survives restarts of the host. Only usable after the first interactive render.
/// </summary>
public sealed class LabProgressStore(IJSRuntime js)
{
    private const string StorageKey = "consensus.labs";

    public async Task<Dictionary<string, LabProgress>> LoadAsync()
    {
        try
        {
            var raw = await js.InvokeAsync<string?>("localStorage.getItem", StorageKey);
            return raw == null ? [] : JsonSerializer.Deserialize<Dictionary<string, LabProgress>>(raw, JsonSerializerOptions.Web) ?? [];
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or JsonException or TaskCanceledException or InvalidOperationException)
        {
            return [];
        }
    }

    public async Task<bool> SaveAsync(string labId, LabProgress progress)
    {
        var all = await LoadAsync();
        if (all.TryGetValue(labId, out var best) && best.Of > 0 && best.Score * progress.Of > progress.Score * best.Of)
            progress = progress with { Score = best.Score, Of = best.Of };
        all[labId] = progress;
        try
        {
            var json = JsonSerializer.Serialize(all, JsonSerializerOptions.Web);
            await js.InvokeVoidAsync("localStorage.setItem", StorageKey, json);
            var stored = await js.InvokeAsync<string?>("localStorage.getItem", StorageKey);
            return stored == json;
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or TaskCanceledException or InvalidOperationException)
        {
            return false;
        }
    }
}
