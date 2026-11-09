using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Grpc.Net.Client;
using VirtualVision.Bridge.V1;

namespace VirtualVision.LoadTest;

/// <summary>
/// Puts load on a running <c>vv serve</c>: many Modbus TCP connections reading a register, and gRPC clients reading a
/// device's state, each as fast as the server answers (or at a set interval). Reports throughput, latency percentiles
/// and errors per protocol as text and JSON. Used by tools/perf/measure.ps1; not shipped.
/// </summary>
public static class Program
{
    private const string Usage = """
        vvload [--modbus host:port] [--connections N] [--grpc http://host:port] [--grpc-clients N] [--device plc1]
               [--seconds S] [--interval-ms MS] [--json result.json]
        """;

    /// <summary>Runs the load.</summary>
    /// <param name="args">Options, see the usage text.</param>
    /// <returns>0 when the run completed, 2 for bad options.</returns>
    public static async Task<int> Main(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        string? modbus = null, grpc = null, json = null;
        string device = "plc1";
        int connections = 10, grpcClients = 0, seconds = 30, intervalMs = 0;
        try
        {
            for (var i = 0; i < args.Length; i++)
            {
                string Value() => ++i < args.Length ? args[i] : throw new ArgumentException(args[i - 1] + " needs a value.");
                switch (args[i])
                {
                    case "--modbus": modbus = Value(); break;
                    case "--connections": connections = int.Parse(Value(), CultureInfo.InvariantCulture); break;
                    case "--grpc": grpc = Value(); break;
                    case "--grpc-clients": grpcClients = int.Parse(Value(), CultureInfo.InvariantCulture); break;
                    case "--device": device = Value(); break;
                    case "--seconds": seconds = int.Parse(Value(), CultureInfo.InvariantCulture); break;
                    case "--interval-ms": intervalMs = int.Parse(Value(), CultureInfo.InvariantCulture); break;
                    case "--json": json = Value(); break;
                    default: throw new ArgumentException("Unknown option: " + args[i]);
                }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine(Usage);
            return 2;
        }

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        var modbusStats = new Stats("modbus-tcp", connections);
        var grpcStats = new Stats("grpc", grpcClients);
        var workers = new List<Task>();
        if (modbus is not null)
        {
            var (host, port) = Endpoint(modbus);
            workers.AddRange(Enumerable.Range(0, connections).Select(n => ModbusWorker(host, port, (ushort)n, intervalMs, modbusStats, stop.Token)));
        }

        GrpcChannel? channel = null;
        if (grpc is not null && grpcClients > 0)
        {
            channel = GrpcChannel.ForAddress(grpc);
            var client = new Simulation.SimulationClient(channel);
            workers.AddRange(Enumerable.Range(0, grpcClients).Select(_ => GrpcWorker(client, device, intervalMs, grpcStats, stop.Token)));
        }

        var clock = Stopwatch.StartNew();
        await Task.WhenAll(workers).ConfigureAwait(false);
        var elapsed = clock.Elapsed.TotalSeconds;
        channel?.Dispose();

        var results = new[] { modbusStats, grpcStats }.Where(s => s.Workers > 0).Select(s => s.Summarize(elapsed)).ToList();
        foreach (var r in results)
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{r.Protocol,-11} clients {r.Clients,4}  requests {r.Requests,9}  {r.PerSecond,9:0} /s  errors {r.Errors,6}  p50 {r.P50Ms,7:0.00} ms  p95 {r.P95Ms,7:0.00} ms  p99 {r.P99Ms,7:0.00} ms  max {r.MaxMs,8:0.00} ms"));
            foreach (var error in r.ErrorKinds)
            {
                Console.WriteLine($"    {error.Key}: {error.Value}");
            }
        }

        if (json is not null)
        {
            await File.WriteAllTextAsync(json, JsonSerializer.Serialize(results, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true })).ConfigureAwait(false);
        }

        return 0;
    }

    private static (string Host, int Port) Endpoint(string text)
    {
        var colon = text.LastIndexOf(':');
        return (text[..colon], int.Parse(text[(colon + 1)..], CultureInfo.InvariantCulture));
    }

    /// <summary>One Modbus TCP connection reading holding register 0 (function 3), reconnecting after errors.</summary>
    private static async Task ModbusWorker(string host, int port, ushort unit, int intervalMs, Stats stats, CancellationToken stop)
    {
        var request = new byte[12];
        var reply = new byte[260];
        ushort transaction = 0;
        while (!stop.IsCancellationRequested)
        {
            using var socket = new TcpClient { NoDelay = true };
            try
            {
                await socket.ConnectAsync(host, port, stop).ConfigureAwait(false);
                var stream = socket.GetStream();
                while (!stop.IsCancellationRequested)
                {
                    transaction++;
                    BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(0), transaction);
                    BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(2), 0);
                    BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(4), 6);
                    request[6] = 1;
                    request[7] = 3;
                    BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(8), 0);
                    BinaryPrimitives.WriteUInt16BigEndian(request.AsSpan(10), 1);
                    var started = Stopwatch.GetTimestamp();
                    await stream.WriteAsync(request, stop).ConfigureAwait(false);
                    await stream.ReadExactlyAsync(reply.AsMemory(0, 8), stop).ConfigureAwait(false);
                    var length = BinaryPrimitives.ReadUInt16BigEndian(reply.AsSpan(4));
                    await stream.ReadExactlyAsync(reply.AsMemory(8, length - 2), stop).ConfigureAwait(false);
                    var ok = BinaryPrimitives.ReadUInt16BigEndian(reply) == transaction && reply[7] == 3;
                    stats.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds, ok ? null : $"exception 0x{reply[8]:X2}");
                    if (intervalMs > 0)
                    {
                        await Task.Delay(intervalMs, stop).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex) when (ex is SocketException or IOException or EndOfStreamException)
            {
                stats.Record(0, ex.GetType().Name);
                await Task.Delay(100, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    /// <summary>One gRPC client reading a device's state.</summary>
    private static async Task GrpcWorker(Simulation.SimulationClient client, string device, int intervalMs, Stats stats, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            var started = Stopwatch.GetTimestamp();
            try
            {
                await client.GetDeviceStateAsync(new DeviceRef { Device = device }, cancellationToken: stop).ConfigureAwait(false);
                stats.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds, null);
                if (intervalMs > 0)
                {
                    await Task.Delay(intervalMs, stop).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Grpc.Core.RpcException ex) when (ex.StatusCode == Grpc.Core.StatusCode.Cancelled && stop.IsCancellationRequested)
            {
                return;
            }
            catch (Grpc.Core.RpcException ex)
            {
                stats.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds, ex.StatusCode.ToString());
            }
        }
    }

    /// <summary>Thread-safe latency and error counts for one protocol.</summary>
    private sealed class Stats(string protocol, int workers)
    {
        private readonly object _gate = new();
        private readonly List<double> _latencies = [];
        private readonly Dictionary<string, int> _errors = [];

        public int Workers { get; } = workers;

        public void Record(double milliseconds, string? error)
        {
            lock (_gate)
            {
                if (error is null)
                {
                    _latencies.Add(milliseconds);
                }
                else
                {
                    _errors[error] = _errors.GetValueOrDefault(error) + 1;
                }
            }
        }

        public Result Summarize(double seconds)
        {
            lock (_gate)
            {
                var sorted = _latencies.Order().ToArray();
                double Percentile(double p) => sorted.Length == 0 ? 0 : sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(p * sorted.Length) - 1)];
                return new Result(protocol, Workers, sorted.Length, sorted.Length / seconds, _errors.Values.Sum(), Percentile(0.5), Percentile(0.95), Percentile(0.99),
                    sorted.Length == 0 ? 0 : sorted[^1], new Dictionary<string, int>(_errors));
            }
        }
    }

    /// <summary>One protocol's result.</summary>
    public sealed record Result(string Protocol, int Clients, int Requests, double PerSecond, int Errors, double P50Ms, double P95Ms, double P99Ms, double MaxMs, IReadOnlyDictionary<string, int> ErrorKinds);
}
