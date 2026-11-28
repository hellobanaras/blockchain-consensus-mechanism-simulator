using System.Text.Json;
using System.Text.Json.Serialization;
using Consensus.Core.Enums;
using Consensus.Core.Interfaces;
using Consensus.Core.Models;
using Consensus.Core.Simulation;
using Consensus.Core.Simulation.Engine;
using Consensus.Core.Simulation.Trace;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Consensus.Web.Controllers;

/// <summary>
/// Steering for live runs owned by this host: transport (start, pause, step, speed),
/// live fault injection and policy changes. Faults and policy changes apply at the
/// start of the next round so every viewer sees the same cause and effect.
/// </summary>
[ApiController]
[Route("api/simulations/{id:guid}")]
public class SimulationControlController : ControllerBase
{
    private const string RunPolicy = "CanRunSimulations";
    private readonly ISimulationService _simulations;

    public SimulationControlController(ISimulationService simulations) => _simulations = simulations;

    /// <summary>
    /// Creates a run on this host and (by default) starts it. <c>algorithm</c> takes a
    /// short name such as "PBFT" or "PoW"; enums may be names or numbers.
    /// </summary>
    [HttpPost("/api/simulations"), Authorize(Policy = RunPolicy)]
    public async Task<IActionResult> Create([FromBody] JsonElement body, [FromQuery] bool start = true)
    {
        CreateSimulationRequest? request;
        try { request = body.Deserialize<CreateSimulationRequest>(RequestJson); }
        catch (JsonException ex) { return BadRequest(new { message = ex.Message }); }
        if (request == null) return BadRequest(new { message = "A simulation request body is required" });

        var errors = request.Validate().ToList();
        if (errors.Count > 0) return BadRequest(new { message = "Invalid simulation parameters", errors });

        var run = await _simulations.CreateSimulationAsync(request);
        var started = start && await _simulations.StartSimulationAsync(run.Id);
        return Created($"/simulation/{run.Id}", new { id = run.Id, seed = run.RandomSeed, started });
    }

    [HttpGet("theatre")]
    [Authorize(Policy = "ViewerOrHigher")]
    public IActionResult GetTheatre(Guid id, [FromQuery] int rounds = 30)
    {
        var snapshot = _simulations.GetTheatreSnapshot(id, Math.Clamp(rounds, 1, 60));
        return snapshot == null
            ? NotFound(new { message = "The run is not live on this host" })
            : Content(TraceJson.Serialize(snapshot), "application/json");
    }

    /// <summary>Recorded round traces for replay, read through the Api host.</summary>
    [HttpGet("trace")]
    [Authorize(Policy = "ViewerOrHigher")]
    public async Task<IActionResult> GetTrace(Guid id, [FromServices] Consensus.Web.Services.IConsensusApiClient api,
        [FromQuery] long from = 1, [FromQuery] int count = 200, CancellationToken ct = default)
    {
        var json = await api.GetTraceJsonAsync(id, from, Math.Clamp(count, 1, 500), ct);
        return json == null
            ? NotFound(new { message = "No recorded trace for this run" })
            : Content(json, "application/json");
    }

    [HttpPost("start"), Authorize(Policy = RunPolicy)]
    public async Task<IActionResult> Start(Guid id) => Result(await _simulations.StartSimulationAsync(id), "start");

    [HttpPost("stop"), Authorize(Policy = RunPolicy)]
    public async Task<IActionResult> Stop(Guid id) => Result(await _simulations.StopSimulationAsync(id), "stop");

    [HttpPost("pause"), Authorize(Policy = RunPolicy)]
    public async Task<IActionResult> Pause(Guid id) => Result(await _simulations.PauseSimulationAsync(id), "pause");

    [HttpPost("resume"), Authorize(Policy = RunPolicy)]
    public async Task<IActionResult> Resume(Guid id) => Result(await _simulations.ResumeSimulationAsync(id), "resume");

    [HttpPost("step"), Authorize(Policy = RunPolicy)]
    public async Task<IActionResult> Step(Guid id) => Result(await _simulations.StepSimulationAsync(id), "step");

    [HttpPost("playback"), Authorize(Policy = RunPolicy)]
    public async Task<IActionResult> Playback(Guid id, [FromBody] PlaybackRequest request) =>
        Result(await _simulations.SetPlaybackAsync(id, request.Rate, request.AutoPace, request.Batch), "change playback of");

    [HttpPost("faults"), Authorize(Policy = RunPolicy)]
    public async Task<IActionResult> InjectFault(Guid id, [FromBody] FaultCommand command)
    {
        if (!FaultTypes.All.Contains(command.Type))
            return BadRequest(new { message = $"Unknown fault type '{command.Type}'", allowed = FaultTypes.All });
        return Result(await _simulations.InjectFaultAsync(id, command), "inject a fault into");
    }

    [HttpPost("policies"), Authorize(Policy = RunPolicy)]
    public async Task<IActionResult> SetPolicy(Guid id, [FromBody] PolicyRequest request) =>
        Result(await _simulations.SetPolicyAsync(id, request.Key, request.Value), $"set policy '{request.Key}' on");

    private IActionResult Result(bool ok, string action) =>
        ok ? Accepted() : Conflict(new { message = $"Could not {action} the run in its current state" });

    public sealed record PlaybackRequest(double? Rate, bool? AutoPace, bool? Batch);

    public sealed record PolicyRequest(string Key, double Value);

    private static readonly JsonSerializerOptions RequestJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new AlgorithmConverter(), new JsonStringEnumConverter() }
    };

    private sealed class AlgorithmConverter : JsonConverter<ConsensusAlgorithm>
    {
        public override ConsensusAlgorithm Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var text = reader.TokenType == JsonTokenType.Number ? reader.GetInt32().ToString() : reader.GetString();
            return SimulationFactory.TryParseAlgorithm(text, out var algorithm)
                ? algorithm
                : throw new JsonException($"Unknown algorithm '{text}'; choose PBFT, PoW, PoS, DPoS or PoET");
        }

        public override void Write(Utf8JsonWriter writer, ConsensusAlgorithm value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString());
    }
}
