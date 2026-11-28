using Microsoft.AspNetCore.DataProtection;
using Consensus.Core.Interfaces;
using Consensus.Core.Repositories;
using Consensus.Core.Services;
using Consensus.Data;
using Consensus.Data.Repositories;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDataProtection().DisableAutomaticKeyGeneration();

// ─── Database ────────────────────────────────────────────────────────────────
builder.Services.AddDbContext<ConsensusDbContext>(options =>
{
    var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
        ?? "Host=localhost;Database=consensusdb;Username=consensus_user;Password=teaching_db_local";
    options.UseNpgsql(connectionString);
});

// ─── Repositories ────────────────────────────────────────────────────────────
builder.Services.AddScoped<ISimulationRunRepository, SimulationRunRepository>();
builder.Services.AddScoped<INodeRepository, NodeRepository>();
builder.Services.AddScoped<IBlockRepository, BlockRepository>();
builder.Services.AddScoped<IConsensusRoundRepository, ConsensusRoundRepository>();
builder.Services.AddScoped<IEventLogRepository, EventLogRepository>();

// ─── Services ────────────────────────────────────────────────────────────────
builder.Services.AddScoped<IAnalyticsService, AnalyticsService>();
// Api host serves READS only; writes throw. The Web host registers the
// runtime-bearing SimulationService — keeping them as separate impls is
// deliberate (see DbBackedSimulationService docstring).
builder.Services.AddScoped<ISimulationService, DbBackedSimulationService>();
// Export service powers SimulationResultsController POST {id}/export. Without
// this registration the controller throws InvalidOperationException at
// activation and the request surfaces as 500 (B-002 from the test report).
builder.Services.AddScoped<ISimulationResultsExportService, SimulationResultsExportService>();
builder.Services.AddScoped<ISimulationMetricsService, SimulationMetricsService>();

// Web issues the application cookie. Both development containers use the same
// content root and key ring so the API can authenticate that identity.
builder.Services.AddIdentity<Consensus.Core.Entities.ApplicationUser, Consensus.Core.Entities.ApplicationRole>()
    .AddEntityFrameworkStores<ConsensusDbContext>();
builder.Services.ConfigureApplicationCookie(options =>
{
    options.Events.OnRedirectToLogin = context => { context.Response.StatusCode = 401; return Task.CompletedTask; };
    options.Events.OnRedirectToAccessDenied = context => { context.Response.StatusCode = 403; return Task.CompletedTask; };
});
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("CanRunSimulations", policy => policy.RequireRole(Consensus.Core.Constants.Roles.CanRunSimulations));
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireRole(Consensus.Core.Constants.Roles.CanRunSimulations).Build();
});

// ─── MVC + OpenAPI ───────────────────────────────────────────────────────────
// IgnoreCycles is required because EF navigation properties form bidirectional
// cycles (SimulationRun.Nodes -> Node.SimulationRun -> SimulationRun.Nodes ...).
// Without this the dashboard's GET /api/v1/Simulations/{id} blew up with
// JsonException mid-stream, the client got malformed JSON, parsing returned
// null, and the page stayed on "Loading Simulation Dashboard..." forever.
builder.Services.AddControllers()
    .AddJsonOptions(o =>
    {
        o.JsonSerializerOptions.ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles;
        // SimulationResultsExportService computes throughput as blocks /
        // totalSeconds. Sims that complete in < 1 ms (or short-circuit on
        // failure) make the denominator zero, producing
        // double.PositiveInfinity. The default JSON serializer refuses
        // those values, surfacing as a 500 mid-export. Allow named float
        // literals so the export still serializes (the consumer can
        // sanitise on read).
        o.JsonSerializerOptions.NumberHandling =
            System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals;
    });
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddLogging();

builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .AllowAnyOrigin()
    .AllowAnyMethod()
    .AllowAnyHeader()));

var app = builder.Build();

// ─── Auto-migrate so a fresh Postgres comes up healthy ───────────────────────
// Web also runs migrations on its startup; whichever host wins the race applies
// them. Postgres rejects duplicate `__EFMigrationsHistory` rows so the loser is
// a no-op.
using (var scope = app.Services.CreateScope())
{
    try
    {
        var db = scope.ServiceProvider.GetRequiredService<ConsensusDbContext>();
        var autoMigrate = builder.Configuration.GetValue<bool>("ConsensusSimulator:AutoMigrateDatabase", true);
        if (autoMigrate)
        {
            await db.Database.MigrateAsync();
        }
    }
    catch (Exception ex)
    {
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
        logger.LogError(ex, "Api startup migration failed; continuing — Web may complete it");
    }
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();

// Readiness includes the database and applied schema, not just a listening socket.
app.MapGet("/health", async (ConsensusDbContext db, CancellationToken cancellationToken) =>
{
    try
    {
        var connected = await db.Database.CanConnectAsync(cancellationToken);
        var ready = connected && !(await db.Database.GetPendingMigrationsAsync(cancellationToken)).Any();
        return ready ? Results.Ok(new { status = "ready" })
            : Results.Json(new { status = "not-ready" }, statusCode: 503);
    }
    catch (Exception)
    {
        return Results.Json(new { status = "not-ready" }, statusCode: 503);
    }
}).AllowAnonymous();

app.Run();

// Make Program accessible for integration tests.
public partial class Program { }
