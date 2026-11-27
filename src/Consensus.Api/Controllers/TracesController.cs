using System.Text;
using System.Text.Json;
using Consensus.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Consensus.Api.Controllers;

/// <summary>
/// Persisted round traces for replaying a finished run. The header and every round are
/// stored as trace JSON, so the response splices them without re-serializing.
/// </summary>
[ApiController]
[Route("api/simulations/{id:guid}/trace")]
[Authorize(Roles = "Admin,Operator,Viewer")]
public class TracesController : ControllerBase
{
    private const int MaxPage = 500;
    private readonly ConsensusDbContext _db;

    public TracesController(ConsensusDbContext db) => _db = db;

    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid id, [FromQuery] long from = 1, [FromQuery] int count = 200, CancellationToken ct = default)
    {
        var run = await _db.SimulationRuns.AsNoTracking()
            .Where(r => r.Id == id)
            .Select(r => new { r.TraceHeader, r.EngineVersion, r.Status })
            .FirstOrDefaultAsync(ct);
        if (run == null) return NotFound(new { message = $"Simulation {id} not found" });
        if (run.TraceHeader == null) return NotFound(new { message = "This run was recorded before round traces existed" });

        var page = Math.Clamp(count, 1, MaxPage);
        var rounds = await _db.ConsensusRounds.AsNoTracking()
            .Where(r => r.SimulationRunId == id && r.RoundNumber >= from && r.Trace != null)
            .OrderBy(r => r.RoundNumber)
            .Take(page)
            .Select(r => r.Trace!)
            .ToListAsync(ct);
        var total = await _db.ConsensusRounds.CountAsync(r => r.SimulationRunId == id && r.Trace != null, ct);

        var json = new StringBuilder(rounds.Sum(r => r.Length) + run.TraceHeader.Length + 256)
            .Append("{\"simulationId\":\"").Append(id).Append('"')
            .Append(",\"engineVersion\":").Append(JsonSerializer.Serialize(run.EngineVersion))
            .Append(",\"status\":\"").Append(run.Status).Append('"')
            .Append(",\"totalRounds\":").Append(total)
            .Append(",\"from\":").Append(from)
            .Append(",\"header\":").Append(run.TraceHeader)
            .Append(",\"rounds\":[").AppendJoin(',', rounds).Append("]}");
        return Content(json.ToString(), "application/json");
    }
}
