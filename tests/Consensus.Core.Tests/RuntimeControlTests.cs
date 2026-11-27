using Consensus.Core.Enums;
using Consensus.Core.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Consensus.Core.Tests;

public class RuntimeControlTests
{
    [Fact]
    public async Task SteppingTheLastRoundCompletesWithoutAnExtraResume()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();
        using var service = CreateService(provider);
        var simulation = await service.CreateSimulationAsync(Runs.Request(Runs.Pbft, rounds: 2));
        Assert.True(await service.PauseSimulationAsync(simulation.Id));
        Assert.True(await service.SetPlaybackAsync(simulation.Id, null, null, true));
        Assert.True(await service.StartSimulationAsync(simulation.Id));
        Assert.True(await service.StepSimulationAsync(simulation.Id));
        await WaitUntil(() => service.GetTheatreSnapshot(simulation.Id)?.Rounds.Count == 1);
        Assert.Equal(SimulationStatus.Paused, simulation.Status);

        Assert.True(await service.StepSimulationAsync(simulation.Id));
        await WaitUntil(() => simulation.Status == SimulationStatus.Completed);
        Assert.Equal(2, service.GetTheatreSnapshot(simulation.Id)!.Rounds.Count);
        Assert.False(await service.ResumeSimulationAsync(simulation.Id));
    }

    [Fact]
    public async Task PausedRunAcceptsAnInterventionBeforeItsNextStep()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();
        using var service = CreateService(provider);
        var simulation = await service.CreateSimulationAsync(Runs.Request(Runs.Pbft, rounds: 4));
        await service.PauseSimulationAsync(simulation.Id);
        await service.SetPlaybackAsync(simulation.Id, null, null, true);
        Assert.True(await service.InjectFaultAsync(simulation.Id, new()
        {
            Type = Consensus.Core.Simulation.Engine.FaultTypes.Crash,
            Nodes = [0]
        }));
        Assert.True(await service.StepSimulationAsync(simulation.Id));
        await WaitUntil(() => service.GetTheatreSnapshot(simulation.Id)?.Rounds.Count == 1);
        var trace = Assert.Single(service.GetTheatreSnapshot(simulation.Id)!.Rounds);
        Assert.Contains(trace.Events, e => e.Kind == Consensus.Core.Simulation.Trace.TraceKind.ViewChange);
        Assert.True(trace.Outcome.Success);
        Assert.Equal(SimulationStatus.Paused, simulation.Status);
        await service.StopSimulationAsync(simulation.Id);
        await WaitUntil(() => simulation.Status == SimulationStatus.Stopped);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public async Task InvalidPlaybackRateIsRejected(double invalid)
    {
        using var provider = new ServiceCollection().BuildServiceProvider();
        using var service = CreateService(provider);
        var simulation = await service.CreateSimulationAsync(Runs.Request(Runs.Pow));
        Assert.False(await service.SetPlaybackAsync(simulation.Id, invalid, null, null));
        Assert.Equal(1, service.GetTheatreSnapshot(simulation.Id)!.Clock.UserRate);
    }

    private static SimulationService CreateService(ServiceProvider provider) => new(
        NullLogger<SimulationService>.Instance,
        provider.GetRequiredService<IServiceScopeFactory>(),
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Simulation:PersistToDb"] = "false"
        }).Build());

    private static async Task WaitUntil(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(10, timeout.Token);
    }
}
