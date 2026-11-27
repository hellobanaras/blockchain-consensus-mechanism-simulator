using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Consensus.Web.Controllers;

/// <summary>
/// Compatibility boundary for retired endpoints that formerly returned synthetic
/// dashboard values. Recorded engine data is available through the observation UI
/// and reproducible experiment artifacts; no replacement measurements are invented.
/// </summary>
[ApiController]
[Route("api/analytics")]
[Authorize(Roles = "Admin,Operator,Viewer")]
public class AnalyticsController : ControllerBase
{
    [HttpGet("summary")]
    [HttpGet("export")]
    [HttpGet("export/chart/{chartType}")]
    [HttpGet("realtime")]
    [HttpPost("report/custom")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status410Gone)]
    public IActionResult LegacyAnalyticsUnavailable()
    {
        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status410Gone,
            Title = "Legacy synthetic analytics are retired",
            Detail = "These legacy endpoints had no recorded measurement source. Inspect a selected simulation and download its observed JSON at /specialized-analytics, or use the saved per-seed data, configurations and provenance at /performance-baselines.",
            Instance = Request.Path
        };
        problem.Extensions["available"] = false;
        problem.Extensions["source"] = "not-instrumented";
        problem.Extensions["recordedAnalyticsUrl"] = "/specialized-analytics";
        problem.Extensions["benchmarkEvidenceUrl"] = "/performance-baselines";
        return StatusCode(StatusCodes.Status410Gone, problem);
    }
}
