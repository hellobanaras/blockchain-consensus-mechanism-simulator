using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Consensus.Core.Simulation;

internal static class FederatedExperiment
{
    const int Features = 16, Clients = 10, Samples = 32, Rounds = 20, WireBytes = 256 * 1024;
    record Example(double[] X, int Y);

    // The network profile is synchronous FedAvg with ten equal-sized local datasets.
    public static async Task<int> Run(string directory)
    {
        Directory.CreateDirectory(directory);
        using var csv = new StreamWriter(Path.Combine(directory, "workload.csv"));
        csv.WriteLine("protocol,seed,round,bytes,accuracy,modelSha256,firstFinalizedHeight,simulationWaitMs,localWorkMs,consensusComputeMs,totalWallMs");
        for (var seed = 600; seed < 615; seed++)
        {
            var data = new Random(seed);
            var partitions = Enumerable.Range(0, Clients).Select(i => Examples(data, Samples, (i - 4.5) / 5)).ToArray();
            var test = Examples(data, 256, 0);
            string[] protocols = ["PoS", "DPoS", "PBFT"];
            new Random(seed + 1000).Shuffle(protocols);
            foreach (var protocol in protocols)
            {
                var request = Args.Parse(["inspect", "--protocol", protocol, "--nodes", "10", "--block", "5000", "--rounds", "2000", "--seed", seed.ToString()]).ToRequest();
                var engine = SimulationFactory.CreateEngine(request, seed);
                var model = new double[Features];
                using var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                using var sender = new TcpClient();
                var connect = sender.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
                using var receiver = await listener.AcceptTcpClientAsync();
                await connect;
                listener.Stop();
                var packet = new byte[WireBytes];
                var received = new byte[WireBytes];
                for (var round = 1; round <= Rounds; round++)
                {
                    var timer = Stopwatch.StartNew();
                    var sum = new double[Features];
                    foreach (var client in partitions)
                    {
                        var local = (double[])model.Clone();
                        foreach (var sample in client)
                        {
                            var residual = sample.Y - Probability(local, sample.X);
                            for (int j = 0; j < Features; j++) local[j] += 0.01 * residual * sample.X[j];
                        }
                        Buffer.BlockCopy(local, 0, packet, 0, Features * sizeof(double));
                        var write = sender.GetStream().WriteAsync(packet.AsMemory());
                        await receiver.GetStream().ReadExactlyAsync(received);
                        await write;
                        for (int j = 0; j < Features; j++) sum[j] += BitConverter.ToDouble(received, j * sizeof(double));
                    }
                    for (int j = 0; j < Features; j++) model[j] = sum[j] / Clients;
                    var digest = Convert.ToHexString(SHA256.HashData(System.Runtime.InteropServices.MemoryMarshal.AsBytes(model.AsSpan())));
                    double work = timer.Elapsed.TotalMilliseconds;
                    var start = engine.Now;
                    var target = engine.Context.Chain.Head.Height + 1;
                    while (!engine.Finished && (engine.Context.Chain.LastFinal()?.Height ?? 0) < target)
                        engine.PlanNextRound();
                    var settled = engine.Context.Chain.PathToGenesis(engine.Context.Chain.Head.Hash).Single(b => b.Height == target);
                    if (settled.FinalizedT == null) throw new InvalidDataException("Coordination barrier failed to settle");
                    double total = timer.Elapsed.TotalMilliseconds;
                    double accuracy = test.Count(s => (Probability(model, s.X) >= 0.5 ? 1 : 0) == s.Y) / (double)test.Length;
                    csv.WriteLine(FormattableString.Invariant($"{protocol},{seed},{round},{Clients * WireBytes},{accuracy:R},{digest},{target},{settled.FinalizedT.Value-start:R},{work:R},{total-work:R},{total:R}"));
                }
            }
        }
        return 0;
    }

    static double Probability(double[] model, double[] x)
    {
        double z = 0;
        for (int i = 0; i < Features; i++) z += model[i] * x[i];
        return 1 / (1 + Math.Exp(-z));
    }

    static Example[] Examples(Random rng, int count, double shift) => Enumerable.Range(0, count).Select(_ =>
    {
        var x = Enumerable.Range(0, Features).Select(_ => 2 * rng.NextDouble() - 1).ToArray();
        x[0] += shift;
        var label = x[0] + x[1] - x[2] + 0.4 * (rng.NextDouble() - 0.5) > 0 ? 1 : 0;
        return new Example(x, label);
    }).ToArray();
}
