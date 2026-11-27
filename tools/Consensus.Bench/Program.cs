using System.Globalization;
using Consensus.Core.Enums;
using Consensus.Core.Models;
using Consensus.Core.Simulation;
using Consensus.Core.Simulation.Engine;
using Consensus.Core.Simulation.Teaching;
using Consensus.Core.Simulation.Trace;

if (args.Length == 2 && args[0] == "federated") return await FederatedExperiment.Run(args[1]);
var options = Args.Parse(args);
if (options.Command == "inspect") return Inspect(options);
if (options.Command == "trace") return WriteTrace(options);
if (options.Command == "suite") return RunSuite(options);

Console.Error.WriteLine("""
    Usage:
      bench inspect --protocol PBFT|PoW|PoS|DPoS|PoET [--nodes 7] [--byz 0] [--behavior b] [--lab]
                    [--rounds 10] [--seed 42] [--latency 50] [--block 2000] [--topology FullMesh]
                    [--fault Type@round[:target]] [--policy key=value] [--attacker 0.3] [--events]
      bench trace   (same options) --out run.json   writes {header, rounds, metrics} as trace JSON
      bench suite --file docs/experiments/S1-baseline.json --out docs/experiments/results/S1 [--reps 30]
    """);
return 1;

static int RunSuite(Args o)
{
    var dir = o.SuiteOut ?? o.Out;
    if (o.SuiteFile == null || dir == null)
    {
        Console.Error.WriteLine("--file and --out are required for suite");
        return 2;
    }

    ExperimentSuiteRunner.WriteSummary(o.SuiteFile, dir, o.Reps);
    Console.WriteLine($"Wrote {Path.Combine(dir, "summary.csv")}");
    return 0;
}

static int WriteTrace(Args o)
{
    var request = o.ToRequest();
    var errors = request.Validate().ToList();
    if (errors.Count > 0 || o.Out == null)
    {
        Console.Error.WriteLine(o.Out == null ? "--out is required" : string.Join(Environment.NewLine, errors));
        return 2;
    }

    var (engine, rounds) = SimulationFactory.Play(request, o.Seed);
    File.WriteAllText(o.Out, TraceJson.Serialize(new { header = engine.Header, rounds, metrics = engine.GetMetrics() }));
    Console.WriteLine($"{rounds.Count} rounds, {rounds.Sum(r => r.Events.Count)} events -> {o.Out}");
    return 0;
}

static int Inspect(Args o)
{
    var request = o.ToRequest();
    var errors = request.Validate().ToList();
    if (errors.Count > 0)
    {
        Console.Error.WriteLine(string.Join(Environment.NewLine, errors));
        return 2;
    }

    var engine = SimulationFactory.CreateEngine(request, o.Seed);
    var h = engine.Header;
    Console.WriteLine($"{h.Protocol} seed={h.Seed} nodes={h.Nodes.Count} byz=[{string.Join(',', h.Nodes.Where(n => n.Byz).Select(n => $"{n.I}:{n.Behavior}"))}] links={h.Links.Count} topology={h.Topology}");
    Console.WriteLine($"  policies: {string.Join(", ", h.Policies.Select(p => $"{p.Key}={p.Value.ToString(CultureInfo.InvariantCulture)}"))}");

    while (!engine.Finished)
    {
        var trace = engine.PlanNextRound();
        trace.Pace = Pacer.Compute(trace, h.LatencyMs, autoPace: true);
        var wall = Pacer.WallMs(trace.Pace, trace.StartT, trace.EndT, 1);
        var kinds = trace.Events.GroupBy(e => e.Kind).OrderBy(g => g.Key)
            .Where(g => g.Key is not (TraceKind.RoundStart or TraceKind.RoundEnd))
            .Select(g => $"{g.Key}:{g.Count()}");
        var o2 = trace.Outcome;
        Console.WriteLine($"r{trace.Round,-3} t={trace.StartT,8:F1}..{trace.EndT,8:F1} {(o2.Success ? "OK  " : "FAIL")} leader={o2.Leader?.ToString() ?? "-"} block={o2.Block ?? "-"} msgs={o2.Messages} lat={o2.CommitLatencyMs:F1} wall={wall / 1000:F1}s {(o2.Reason != null ? $"[{o2.Reason}] " : "")}| {string.Join(' ', kinds)}");
        if (o.Events)
        {
            foreach (var e in trace.Events.Where(e => e.Kind is not (TraceKind.MsgSend or TraceKind.TimerStart)))
                Console.WriteLine($"     {e.T,9:F1} {e.Kind,-16} n={e.Node?.ToString() ?? "-",-3} b={e.Block ?? "-",-9} {Fmt(e.Data)}");
        }
    }

    Console.WriteLine("metrics:");
    foreach (var (key, value) in engine.GetMetrics()) Console.WriteLine($"  {key} = {Fmt(value)}");
    return 0;
}

static string Fmt(object? value) => value switch
{
    null => "",
    Dictionary<string, object> d => string.Join(' ', d.Select(kv => $"{kv.Key}={Fmt(kv.Value)}")),
    System.Collections.IEnumerable e and not string => "[" + string.Join(',', e.Cast<object>().Select(Fmt)) + "]",
    double x => x.ToString("0.####", CultureInfo.InvariantCulture),
    _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""
};

sealed class Args
{
    public string Command { get; private set; } = "";
    public string Protocol { get; private set; } = "PBFT";
    public int Nodes { get; private set; } = 7;
    public int Byzantine { get; private set; }
    public string? Behavior { get; private set; }
    public bool Lab { get; private set; }
    public int Rounds { get; private set; } = 10;
    public int Seed { get; private set; } = 42;
    public int Latency { get; private set; } = 50;
    public int BlockMs { get; private set; } = 2000;
    public NetworkTopologyType Topology { get; private set; } = NetworkTopologyType.FullMesh;
    public double? Attacker { get; private set; }
    public bool Events { get; private set; }
    public string? Out { get; private set; }
    public string? SuiteFile { get; private set; }
    public string? SuiteOut { get; private set; }
    public int? Reps { get; private set; }
    public List<FaultCommand> Faults { get; } = new();
    public Dictionary<string, object> Config { get; } = new();

    public static Args Parse(string[] argv)
    {
        var a = new Args { Command = argv.Length > 0 ? argv[0] : "" };
        for (var i = 1; i < argv.Length; i++)
        {
            string Next() => argv[++i];
            switch (argv[i])
            {
                case "--protocol": a.Protocol = Next(); break;
                case "--nodes": a.Nodes = int.Parse(Next()); break;
                case "--byz": a.Byzantine = int.Parse(Next()); break;
                case "--behavior": a.Behavior = Next(); break;
                case "--byz-nodes":
                {
                    var nodes = Next().Split(',').Select(int.Parse).ToArray();
                    a.Config["byzantineNodes"] = nodes;
                    a.Byzantine = nodes.Length;
                    break;
                }
                case "--lab": a.Lab = true; break;
                case "--rounds": a.Rounds = int.Parse(Next()); break;
                case "--seed": a.Seed = int.Parse(Next()); break;
                case "--latency": a.Latency = int.Parse(Next()); break;
                case "--block": a.BlockMs = int.Parse(Next()); break;
                case "--topology": a.Topology = Enum.Parse<NetworkTopologyType>(Next(), true); break;
                case "--attacker": a.Attacker = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--events": a.Events = true; break;
                case "--out":
                    a.Out = Next();
                    if (a.Command == "suite") a.SuiteOut = a.Out;
                    break;
                case "--file": a.SuiteFile = Next(); break;
                case "--reps": a.Reps = int.Parse(Next()); break;
                case "--policy":
                {
                    var kv = Next().Split('=', 2);
                    a.Config[kv[0]] = double.Parse(kv[1], CultureInfo.InvariantCulture);
                    break;
                }
                case "--fault":
                {
                    var spec = Next();
                    var at = spec.Split('@', 2);
                    var rest = at[1].Split(':', 2);
                    var target = rest.Length > 1 ? rest[1] : null;
                    a.Faults.Add(new FaultCommand
                    {
                        Type = at[0],
                        AtRound = long.Parse(rest[0]),
                        Target = target is "leader" ? "leader" : null,
                        Nodes = target is { } t && t != "leader" ? t.Split(',').Select(int.Parse).ToArray() : null
                    });
                    break;
                }
            }
        }
        return a;
    }

    public CreateSimulationRequest ToRequest()
    {
        if (!SimulationFactory.TryParseAlgorithm(Protocol, out var algorithm))
            throw new ArgumentException($"Unknown protocol '{Protocol}'; choose PBFT, PoW, PoS, DPoS or PoET");
        var config = new Dictionary<string, object>(Config);
        if (Behavior != null) config["byzantineBehavior"] = Behavior;
        if (Attacker.HasValue) config["attackerHashShare"] = Attacker.Value;
        return new CreateSimulationRequest
        {
            Name = "bench",
            Algorithm = algorithm,
            NodeCount = Nodes,
            ByzantineNodeCount = Byzantine,
            LabMode = Lab,
            MaxRounds = Rounds,
            RandomSeed = Seed,
            NetworkLatencyMs = Latency,
            BlockTimeMs = BlockMs,
            NetworkTopology = Topology,
            Faults = Faults,
            AlgorithmConfiguration = config
        };
    }
}
