// Sample inspection program in C#. Start the simulation first:
//   vv serve samples/line-a/line-a.vvproj --scenario samples/line-a/external-program.scenario.json
// then run this program. It waits for a part on the PLC, inspects it, moves it and reports back.
using Grpc.Core;
using Grpc.Net.Client;
using VirtualVision.Bridge.V1;

var address = args.Length > 0 ? args[0] : "http://127.0.0.1:50051";
var cycles = args.Length > 1 ? int.Parse(args[1]) : 20;

using var channel = GrpcChannel.ForAddress(address);
var plc = new Plc.PlcClient(channel);
var camera = new Camera.CameraClient(channel);
var motion = new Motion.MotionClient(channel);
var report = new Report.ReportClient(channel);

await motion.HomeAsync(new HomeRequest { Device = "gantry", Axis = "X" });
await motion.HomeAsync(new HomeRequest { Device = "gantry", Axis = "Z" });

for (var i = 1; i <= cycles; i++)
{
    await WaitForTag(plc, "Part.Present", 1);
    await report.BeginCycleAsync(new CycleBegin { Line = "csharp" });

    var frame = await camera.GrabAsync(
        new GrabRequest { Device = "cam1", IncludePixels = true },
        deadline: DateTime.UtcNow.AddSeconds(5));
    var ok = frame.Result == Inspection.Ok;

    await WriteTag(plc, "Vision.Result", ok ? 1 : 2);
    await Move(motion, "X", 300);
    await Move(motion, "X", 0);
    await WriteTag(plc, "Vision.Done", 1);

    await WaitForTag(plc, "Part.Present", 0);
    await WriteTag(plc, "Vision.Done", 0);
    var cycle = await report.EndCycleAsync(new CycleEnd { Line = "csharp", Ok = ok });
    Console.WriteLine($"cycle {i}: frame {frame.FrameNumber} {frame.Result} {frame.Pixels.Length} bytes, {cycle.DurationMs:0.0} ms");
}

var stats = await report.GetStatisticsAsync(new StatisticsRequest { Line = "csharp" });
Console.WriteLine($"done: {stats.Ok}/{stats.Total} ok, mean {stats.MeanMs:0.0} ms, p95 {stats.P95Ms:0.0} ms");

static async Task Move(Motion.MotionClient motion, string axis, double position)
{
    var request = new MoveRequest { Device = "gantry", VelocityMmPerS = 500, AccelerationMmPerS2 = 3000 };
    request.TargetsMm[axis] = position;
    var result = await motion.MoveAsync(request);
    if (result.Outcome != "Completed")
    {
        throw new InvalidOperationException($"Move failed: {result.Outcome} {result.Message}");
    }
}

static async Task WriteTag(Plc.PlcClient plc, string tag, double value)
{
    var values = new TagValues { Device = "plc1" };
    values.Values.Add(new TagValue { Tag = tag, Value = value });
    await plc.WriteTagsAsync(values);
}

static async Task WaitForTag(Plc.PlcClient plc, string tag, double expected)
{
    var names = new TagNames { Device = "plc1" };
    names.Tags.Add(tag);
    using var watch = plc.WatchTags(names);
    await foreach (var update in watch.ResponseStream.ReadAllAsync())
    {
        if (update.Values.Any(v => v.Tag == tag && v.Value == expected))
        {
            return;
        }
    }

    throw new InvalidOperationException("The simulation ended while waiting for " + tag);
}
