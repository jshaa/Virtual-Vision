using System.Threading.Channels;
using Google.Protobuf;
using Grpc.Core;
using VirtualVision.Abstractions;
using VirtualVision.Application.Running;
using VirtualVision.Application.Scenarios;
using VirtualVision.Bridge.V1;
using VirtualVision.Engine;
using AbsInspection = VirtualVision.Abstractions.InspectionResult;
using ProtoCamera = VirtualVision.Bridge.V1.Camera;
using ProtoFrame = VirtualVision.Bridge.V1.Frame;
using ProtoIo = VirtualVision.Bridge.V1.Io;
using ProtoMessages = VirtualVision.Bridge.V1.Messages;
using ProtoMotion = VirtualVision.Bridge.V1.Motion;
using ProtoPlc = VirtualVision.Bridge.V1.Plc;
using ProtoReport = VirtualVision.Bridge.V1.Report;
using ProtoSimulation = VirtualVision.Bridge.V1.Simulation;

namespace VirtualVision.Bridge.Grpc;

/// <summary>Everything here runs on Kestrel threads and reaches the models only through the engine gateway.</summary>
internal abstract class EngineBackedService(BridgeContext context)
{
    protected BridgeContext Bridge { get; } = context;

    protected SimulationEngine Engine => Bridge.Session.Engine;

    protected DeviceHost Host => Bridge.Session.Host;

    protected Task<T> OnEngine<T>(Func<T> work, ServerCallContext call) => Engine.InvokeAsync(work, call.CancellationToken);

    protected Task<Ack> AckOnEngine(Action work, ServerCallContext call) => Engine.InvokeAsync(
        () =>
        {
            work();
            return new Ack { SimTimeNs = Engine.Now.Nanoseconds };
        },
        call.CancellationToken);
}

internal sealed class SimulationService(BridgeContext context) : ProtoSimulation.SimulationBase
{
    private readonly Helper _h = new(context);

    public override Task<SimInfo> GetInfo(Empty request, ServerCallContext call) => _h.Run(
        () => new SimInfo
        {
            Project = context.Session.Project.Name,
            ClockMode = context.Session.Engine.Mode.ToString(),
            SimTimeNs = context.Session.Engine.Now.Nanoseconds,
            Seed = context.Session.Engine.Seed,
            EngineState = context.Session.Engine.State.ToString(),
        },
        call);

    public override Task<DeviceList> ListDevices(Empty request, ServerCallContext call) => _h.Run(
        () =>
        {
            var list = new DeviceList();
            foreach (var definition in context.Session.Project.Devices)
            {
                var device = context.Session.Host.Get(definition.Id);
                var info = new DeviceInfo
                {
                    Id = definition.Id,
                    Type = definition.Type,
                    DisplayName = definition.DisplayName,
                    Health = device.Health.ToString(),
                };
                info.Capabilities.AddRange(Capabilities(device));
                foreach (var face in context.Session.Host.FacesOf(definition.Id))
                {
                    info.Endpoints.Add($"{face.Protocol}://{face.Endpoint}");
                }

                list.Devices.Add(info);
            }

            return list;
        },
        call);

    public override Task<DeviceState> GetDeviceState(DeviceRef request, ServerCallContext call) => _h.Run(
        () =>
        {
            var snapshot = context.Session.Host.Get(request.Device).CaptureSnapshot();
            var state = new DeviceState { Device = request.Device, Health = snapshot.Health.ToString(), SimTimeNs = context.Session.Engine.Now.Nanoseconds };
            foreach (var value in snapshot.Values)
            {
                state.Values.Add(new NamedValue { Name = value.Key, Value = value.Value });
            }

            return state;
        },
        call);

    public override Task<ManualCommandList> ListManualCommands(DeviceRef request, ServerCallContext call) => _h.Run(
        () =>
        {
            var list = new ManualCommandList();
            foreach (var command in context.Session.Host.GetCapability<IManualControl>(request.Device).ManualCommands)
            {
                var info = new ManualCommandInfo { Id = command.Id, DisplayName = command.DisplayName };
                foreach (var parameter in command.Parameters)
                {
                    info.Parameters.Add(new ManualParameterInfo { Name = parameter.Name, DisplayName = parameter.DisplayName, DefaultValue = parameter.DefaultValue });
                }

                list.Commands.Add(info);
            }

            return list;
        },
        call);

    public override Task<ManualReply> ExecuteManual(ManualRequest request, ServerCallContext call) => _h.Run(
        () => new ManualReply { Result = context.Session.Host.GetCapability<IManualControl>(request.Device).Execute(request.Command, request.Arguments) },
        call);

    public override Task<Ack> ArmFault(FaultRequest request, ServerCallContext call) => _h.Ack(
        () => context.Session.Host.Faults(request.Device).Arm(new FaultSpec(
            request.Kind,
            request.Probability > 0 ? request.Probability : 1,
            request.Count > 0 ? request.Count : null,
            request.Magnitude,
            string.IsNullOrEmpty(request.Text) ? null : request.Text)),
        call);

    public override Task<Ack> ClearFaults(DeviceRef request, ServerCallContext call) => _h.Ack(() => context.Session.Host.Faults(request.Device).Clear(), call);

    public override Task<Ack> ResetDevice(DeviceRef request, ServerCallContext call) => _h.Ack(() => context.Session.Host.Get(request.Device).Reset(), call);

    public override async Task SubscribeEvents(EventFilter request, IServerStreamWriter<SimEventMessage> stream, ServerCallContext call)
    {
        var sources = request.Sources.ToHashSet(StringComparer.Ordinal);
        var prefixes = request.KindPrefixes.ToArray();
        using var pump = new EventPump(
            context.Session.Engine,
            filter: e => (sources.Count == 0 || sources.Contains(e.Source)) && (prefixes.Length == 0 || Array.Exists(prefixes, p => e.Kind.StartsWith(p, StringComparison.Ordinal))));
        while (!call.CancellationToken.IsCancellationRequested)
        {
            foreach (var e in pump.ReadBatch())
            {
                await stream.WriteAsync(new SimEventMessage
                {
                    SimTimeNs = e.Time.Nanoseconds,
                    Sequence = e.Sequence,
                    Source = e.Source,
                    Kind = e.Kind,
                    Detail = e.Detail,
                    Severity = e.Severity.ToString(),
                }).ConfigureAwait(false);
            }

            try
            {
                await Task.Delay(10, call.CancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    public override async Task JoinLockstep(IAsyncStreamReader<LockstepAck> requests, IServerStreamWriter<LockstepTick> responses, ServerCallContext call)
    {
        if (!await requests.MoveNext(call.CancellationToken).ConfigureAwait(false))
        {
            return;
        }

        var participant = context.Session.Engine.Lockstep.Join(requests.Current.Participant);
        try
        {
            var acknowledgements = Task.Run(
                async () =>
                {
                    await foreach (var ack in requests.ReadAllAsync(call.CancellationToken).ConfigureAwait(false))
                    {
                        participant.Acknowledge(ack.Tick);
                    }
                },
                call.CancellationToken);

            await foreach (var (tick, time) in participant.Ticks.ReadAllAsync(call.CancellationToken).ConfigureAwait(false))
            {
                await responses.WriteAsync(new LockstepTick { Tick = tick, SimTimeNs = time.Nanoseconds }).ConfigureAwait(false);
                if (acknowledgements.IsCompleted)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The client went away.
        }
        finally
        {
            participant.Leave();
        }
    }

    private static IEnumerable<string> Capabilities(IVirtualDevice device)
    {
        if (device.GetCapability<IPlcMemory>() is not null)
        {
            yield return "plc";
        }

        if (device.GetCapability<ICamera>() is not null)
        {
            yield return "camera";
        }

        if (device.GetCapability<IMotionController>() is not null)
        {
            yield return "motion";
        }

        if (device.GetCapability<IDigitalIo>() is not null)
        {
            yield return "io";
        }

        if (device.GetCapability<IMessageChannel>() is not null)
        {
            yield return "messages";
        }

        if (device.GetCapability<IManualControl>() is not null)
        {
            yield return "manual";
        }
    }

    private sealed class Helper(BridgeContext bridge) : EngineBackedService(bridge)
    {
        public Task<T> Run<T>(Func<T> work, ServerCallContext call) => OnEngine(work, call);

        public Task<Ack> Ack(Action work, ServerCallContext call) => AckOnEngine(work, call);
    }
}

internal sealed class PlcService(BridgeContext context) : ProtoPlc.PlcBase
{
    private SimulationEngine Engine => context.Session.Engine;

    private IPlcMemory Plc(string device) => context.Session.Host.GetCapability<IPlcMemory>(device);

    public override Task<TagNames> ListTags(DeviceRef request, ServerCallContext call) => Engine.InvokeAsync(
        () =>
        {
            var names = new TagNames { Device = request.Device };
            names.Tags.AddRange(Plc(request.Device).TagNames);
            return names;
        },
        call.CancellationToken);

    public override Task<TagValues> ReadTags(TagNames request, ServerCallContext call) => Engine.InvokeAsync(
        () =>
        {
            var plc = Plc(request.Device);
            var values = new TagValues { Device = request.Device, SimTimeNs = Engine.Now.Nanoseconds };
            foreach (var tag in request.Tags)
            {
                values.Values.Add(new V1.TagValue { Tag = tag, Value = plc.ReadTag(tag) });
            }

            return values;
        },
        call.CancellationToken);

    public override Task<Ack> WriteTags(TagValues request, ServerCallContext call) => Engine.InvokeAsync(
        () =>
        {
            var plc = Plc(request.Device);
            foreach (var value in request.Values)
            {
                plc.WriteTag(value.Tag, value.Value);
            }

            return new Ack { SimTimeNs = Engine.Now.Nanoseconds };
        },
        call.CancellationToken);

    public override async Task WatchTags(TagNames request, IServerStreamWriter<TagValues> stream, ServerCallContext call)
    {
        var wanted = request.Tags.ToHashSet(StringComparer.Ordinal);
        var channel = Channel.CreateUnbounded<TagValues>(new UnboundedChannelOptions { SingleReader = true });
        void OnChanged(string tag, double value)
        {
            if (wanted.Count == 0 || wanted.Contains(tag))
            {
                var update = new TagValues { Device = request.Device, SimTimeNs = Engine.Now.Nanoseconds };
                update.Values.Add(new V1.TagValue { Tag = tag, Value = value });
                channel.Writer.TryWrite(update);
            }
        }

        var initial = await Engine.InvokeAsync(
            () =>
            {
                var plc = Plc(request.Device);
                var values = new TagValues { Device = request.Device, SimTimeNs = Engine.Now.Nanoseconds };
                foreach (var tag in wanted.Count == 0 ? plc.TagNames : (IEnumerable<string>)request.Tags)
                {
                    values.Values.Add(new V1.TagValue { Tag = tag, Value = plc.ReadTag(tag) });
                }

                // Subscribed in the same engine step as the read, so no change can fall between them.
                plc.TagChanged += OnChanged;
                return values;
            },
            call.CancellationToken).ConfigureAwait(false);

        try
        {
            await stream.WriteAsync(initial).ConfigureAwait(false);
            await foreach (var update in channel.Reader.ReadAllAsync(call.CancellationToken).ConfigureAwait(false))
            {
                await stream.WriteAsync(update).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // The client went away.
        }
        finally
        {
            Engine.Post(() => Plc(request.Device).TagChanged -= OnChanged);
        }
    }
}

internal sealed class CameraService(BridgeContext context) : ProtoCamera.CameraBase
{
    private SimulationEngine Engine => context.Session.Engine;

    private static ProtoFrame ToMessage(CameraFrame frame, bool includePixels)
    {
        var message = new ProtoFrame
        {
            Camera = frame.CameraId,
            FrameNumber = frame.FrameNumber,
            TriggerTimeNs = frame.TriggerTime.Nanoseconds,
            ReadyTimeNs = frame.ReadyTime.Nanoseconds,
            Width = frame.Width,
            Height = frame.Height,
            PixelFormat = frame.PixelFormat,
            Result = frame.Result == AbsInspection.Ok ? Inspection.Ok : Inspection.Ng,
            Score = frame.Score,
        };

        if (includePixels)
        {
            // Rendered off the engine thread: image work must not hold up simulation time.
            message.Pixels = UnsafeByteOperations.UnsafeWrap(frame.ReadPixels());
        }

        return message;
    }

    public override async Task<ProtoFrame> Grab(GrabRequest request, ServerCallContext call)
    {
        var frame = await Engine.InvokeDeferredAsync<CameraFrame>(
            tcs =>
            {
                var camera = context.Session.Host.GetCapability<ICamera>(request.Device);
                void OnFrame(CameraFrame f)
                {
                    camera.FrameReady -= OnFrame;
                    tcs.TrySetResult(f);
                }

                camera.FrameReady += OnFrame;
                if (!camera.Trigger())
                {
                    camera.FrameReady -= OnFrame;
                    tcs.TrySetException(new InvalidOperationException($"Camera '{request.Device}' rejected the trigger."));
                }
            },
            call.CancellationToken).ConfigureAwait(false);
        return ToMessage(frame, request.IncludePixels);
    }

    public override async Task StreamFrames(GrabRequest request, IServerStreamWriter<ProtoFrame> stream, ServerCallContext call)
    {
        var channel = Channel.CreateBounded<CameraFrame>(new BoundedChannelOptions(64) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
        void OnFrame(CameraFrame f) => channel.Writer.TryWrite(f);
        await Engine.InvokeAsync(
            () =>
            {
                context.Session.Host.GetCapability<ICamera>(request.Device).FrameReady += OnFrame;
                return true;
            },
            call.CancellationToken).ConfigureAwait(false);
        try
        {
            await foreach (var frame in channel.Reader.ReadAllAsync(call.CancellationToken).ConfigureAwait(false))
            {
                await stream.WriteAsync(ToMessage(frame, request.IncludePixels)).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // The client went away.
        }
        finally
        {
            Engine.Post(() => context.Session.Host.GetCapability<ICamera>(request.Device).FrameReady -= OnFrame);
        }
    }
}

internal sealed class MotionService(BridgeContext context) : ProtoMotion.MotionBase
{
    private SimulationEngine Engine => context.Session.Engine;

    private IMotionController Controller(string device) => context.Session.Host.GetCapability<IMotionController>(device);

    private Task<MotionResult> Follow(Func<MotionOperation> start, ServerCallContext call) => Engine.InvokeDeferredAsync<MotionResult>(
        tcs => start().OnFinished(op => tcs.TrySetResult(new MotionResult
        {
            Outcome = op.Outcome.ToString(),
            Message = op.Message,
            SimTimeNs = Engine.Now.Nanoseconds,
        })),
        call.CancellationToken);

    public override Task<MotionResult> Home(HomeRequest request, ServerCallContext call) => Follow(() => Controller(request.Device).Home(request.Axis), call);

    public override Task<MotionResult> Move(MoveRequest request, ServerCallContext call) => Follow(
        () => Controller(request.Device).MoveLinear(
            request.TargetsMm.ToDictionary(t => t.Key, t => t.Value, StringComparer.Ordinal),
            new MotionProfile(request.VelocityMmPerS, request.AccelerationMmPerS2)),
        call);

    public override Task<Ack> Stop(StopRequest request, ServerCallContext call) => Engine.InvokeAsync(
        () =>
        {
            Controller(request.Device).Stop(request.Axis, request.Immediate ? StopMode.Immediate : StopMode.Decelerate);
            return new Ack { SimTimeNs = Engine.Now.Nanoseconds };
        },
        call.CancellationToken);

    public override Task<AxisStateReply> GetAxisState(AxisRef request, ServerCallContext call) => Engine.InvokeAsync(
        () =>
        {
            var state = Controller(request.Device).GetState(request.Axis);
            return new AxisStateReply
            {
                PositionMm = state.PositionMm,
                VelocityMmPerS = state.VelocityMmPerS,
                Status = state.Status.ToString(),
                IsHomed = state.IsHomed,
                AlarmCode = state.AlarmCode,
                SimTimeNs = Engine.Now.Nanoseconds,
            };
        },
        call.CancellationToken);
}

internal sealed class IoService(BridgeContext context) : ProtoIo.IoBase
{
    private SimulationEngine Engine => context.Session.Engine;

    public override Task<IoLevels> GetLevels(DeviceRef request, ServerCallContext call) => Engine.InvokeAsync(
        () =>
        {
            var io = context.Session.Host.GetCapability<IDigitalIo>(request.Device);
            var levels = new IoLevels { SimTimeNs = Engine.Now.Nanoseconds };
            for (var i = 0; i < io.InputCount; i++)
            {
                levels.Inputs.Add(io.ReadInput(i));
            }

            for (var i = 0; i < io.OutputCount; i++)
            {
                levels.Outputs.Add(io.ReadOutput(i));
            }

            return levels;
        },
        call.CancellationToken);

    public override Task<Ack> SetLevel(SetLevelRequest request, ServerCallContext call) => Engine.InvokeAsync(
        () =>
        {
            var io = context.Session.Host.GetCapability<IDigitalIo>(request.Device);
            var count = request.Output ? io.OutputCount : io.InputCount;
            if (request.Channel < 0 || request.Channel >= count)
            {
                throw new ArgumentException($"Channel {request.Channel} is out of range.");
            }

            if (request.Output)
            {
                io.SetOutput(request.Channel, request.Level);
            }
            else
            {
                io.SetInput(request.Channel, request.Level);
            }

            return new Ack { SimTimeNs = Engine.Now.Nanoseconds };
        },
        call.CancellationToken);
}

internal sealed class MessagesService(BridgeContext context) : ProtoMessages.MessagesBase
{
    private SimulationEngine Engine => context.Session.Engine;

    public override Task<SendReply> Send(TextMessage request, ServerCallContext call) => Engine.InvokeAsync(
        () => new SendReply { Delivered = context.Session.Host.GetCapability<IMessageChannel>(request.Device).Send(request.Text) },
        call.CancellationToken);

    public override async Task Watch(DeviceRef request, IServerStreamWriter<TextMessage> stream, ServerCallContext call)
    {
        var channel = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
        void OnMessage(string text) => channel.Writer.TryWrite(text);
        await Engine.InvokeAsync(
            () =>
            {
                context.Session.Host.GetCapability<IMessageChannel>(request.Device).MessageReceived += OnMessage;
                return true;
            },
            call.CancellationToken).ConfigureAwait(false);
        try
        {
            await foreach (var text in channel.Reader.ReadAllAsync(call.CancellationToken).ConfigureAwait(false))
            {
                await stream.WriteAsync(new TextMessage { Device = request.Device, Text = text }).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // The client went away.
        }
        finally
        {
            Engine.Post(() => context.Session.Host.GetCapability<IMessageChannel>(request.Device).MessageReceived -= OnMessage);
        }
    }
}

internal sealed class ReportService(BridgeContext context) : ProtoReport.ReportBase
{
    private SimulationEngine Engine => context.Session.Engine;

    public override Task<Ack> Signal(SignalRequest request, ServerCallContext call) => Engine.InvokeAsync(
        () =>
        {
            var runner = context.Session.CurrentRunner ?? throw new InvalidOperationException("No scenario is running.");
            runner.Signal(request.Name);
            return new Ack { SimTimeNs = Engine.Now.Nanoseconds };
        },
        call.CancellationToken);

    public override Task<CycleReply> BeginCycle(CycleBegin request, ServerCallContext call) => Engine.InvokeAsync(
        () =>
        {
            context.Cycles.Begin(request.Line);
            return new CycleReply();
        },
        call.CancellationToken);

    public override Task<CycleReply> EndCycle(CycleEnd request, ServerCallContext call) => Engine.InvokeAsync(
        () => new CycleReply { DurationMs = context.Cycles.End(request.Line, request.Ok, request.Detail) },
        call.CancellationToken);

    public override Task<Statistics> GetStatistics(StatisticsRequest request, ServerCallContext call) => Engine.InvokeAsync(
        () =>
        {
            var stats = context.Cycles.GetStatistics(request.Line);
            var c = stats.CycleTime;
            return new Statistics
            {
                Total = stats.TotalCycles,
                Ok = stats.OkCycles,
                MeanMs = c.Mean,
                P50Ms = c.P50,
                P95Ms = c.P95,
                P99Ms = c.P99,
                MaxMs = c.Max,
                StdDevMs = c.StdDev,
            };
        },
        call.CancellationToken);
}
