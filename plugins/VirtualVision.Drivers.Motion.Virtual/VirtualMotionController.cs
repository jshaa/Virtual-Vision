using System.Globalization;
using VirtualVision.Abstractions;

namespace VirtualVision.Drivers;

/// <summary>Settings of one axis.</summary>
public sealed class AxisOptions
{
    /// <summary>Axis name.</summary>
    public string Name { get; set; } = "X";

    /// <summary>Lower soft limit.</summary>
    public double MinMm { get; set; } = -1000;

    /// <summary>Upper soft limit.</summary>
    public double MaxMm { get; set; } = 1000;

    /// <summary>Position at power-on.</summary>
    public double InitialMm { get; set; }

    /// <summary>Position after homing.</summary>
    public double HomeMm { get; set; }

    /// <summary>Homing speed.</summary>
    public double HomeVelocityMmPerS { get; set; } = 50;

    /// <summary>Homing acceleration.</summary>
    public double HomeAccelerationMmPerS2 { get; set; } = 200;
}

/// <summary>Settings of a virtual motion controller.</summary>
public sealed class MotionOptions
{
    /// <summary>The axes. Defaults to a single axis X when empty.</summary>
    public List<AxisOptions> Axes { get; set; } = [];

    /// <summary>Time added after the profile ends, simulating servo settling.</summary>
    public double SettleMs { get; set; }
}

/// <summary>
/// A multi-axis motion controller. Positions come from closed-form profiles, so reading state costs nothing and needs
/// no time stepping. Supported faults: servo-alarm, following-error and limit-trip (Magnitude = fraction of the move
/// at which they strike, default 0.5), home-failure, and settle-delay (Magnitude = ms).
/// </summary>
public sealed class VirtualMotionController : VirtualDeviceBase, IMotionController, IManualControl
{
    private readonly MotionOptions _options;
    private readonly Dictionary<string, Axis> _axes = new(StringComparer.Ordinal);
    private readonly List<Axis> _axisOrder = [];

    /// <summary>Creates the controller.</summary>
    /// <param name="id">Unique device id.</param>
    /// <param name="options">Settings.</param>
    public VirtualMotionController(string id, MotionOptions options)
        : base(id)
    {
        _options = options;
        var axes = options.Axes.Count > 0 ? options.Axes : [new AxisOptions()];
        foreach (var axisOptions in axes)
        {
            if (axisOptions.MinMm > axisOptions.MaxMm)
            {
                throw new ArgumentException($"Axis '{axisOptions.Name}' has a lower limit above its upper limit.", nameof(options));
            }

            var axis = new Axis(axisOptions);
            if (!_axes.TryAdd(axis.Options.Name, axis))
            {
                throw new ArgumentException($"Duplicate axis '{axis.Options.Name}'.", nameof(options));
            }

            _axisOrder.Add(axis);
        }

        var firstAxis = _axisOrder[0].Options.Name;
        ManualCommands =
        [
            new ManualCommand("home", "원점복귀", [new ManualParameter("axis", "축", ManualParameterKind.Text, firstAxis)]),
            new ManualCommand("move-abs", "절대 이동",
            [
                new ManualParameter("axis", "축", ManualParameterKind.Text, firstAxis),
                new ManualParameter("position", "위치 (mm)", ManualParameterKind.Number, "100"),
                new ManualParameter("velocity", "속도 (mm/s)", ManualParameterKind.Number, "100"),
                new ManualParameter("acceleration", "가속도 (mm/s²)", ManualParameterKind.Number, "500"),
            ]),
            new ManualCommand("jog", "조그 (상대 이동)",
            [
                new ManualParameter("axis", "축", ManualParameterKind.Text, firstAxis),
                new ManualParameter("distance", "거리 (mm)", ManualParameterKind.Number, "10"),
                new ManualParameter("velocity", "속도 (mm/s)", ManualParameterKind.Number, "50"),
            ]),
            new ManualCommand("stop", "정지", [new ManualParameter("axis", "축", ManualParameterKind.Text, firstAxis)]),
            new ManualCommand("reset", "알람 리셋", []),
        ];
    }

    /// <inheritdoc />
    public IReadOnlyList<string> Axes => _axisOrder.ConvertAll(a => a.Options.Name);

    /// <inheritdoc />
    public IReadOnlyList<ManualCommand> ManualCommands { get; }

    /// <inheritdoc />
    public MotionOperation Home(string axis)
    {
        var target = GetAxis(axis);
        var operation = new MotionOperation();
        if (Reject(target, operation))
        {
            return operation;
        }

        if (Context.Faults.TryFire("home-failure", out _))
        {
            RaiseAlarm(target, operation, "HOME");
            return operation;
        }

        var distance = Math.Abs(target.Options.HomeMm - PositionOf(target));
        var profile = new TrapezoidProfile(distance, target.Options.HomeVelocityMmPerS, target.Options.HomeAccelerationMmPerS2, target.Options.HomeAccelerationMmPerS2);
        var direction = new Dictionary<Axis, double> { [target] = Math.Sign(target.Options.HomeMm - PositionOf(target)) };
        Begin(direction, profile, operation, AxisStatus.Homing, onDone: () => target.IsHomed = true);
        return operation;
    }

    /// <inheritdoc />
    public MotionOperation MoveAbsolute(string axis, double positionMm, MotionProfile profile)
    {
        return MoveLinear(new Dictionary<string, double> { [axis] = positionMm }, profile);
    }

    /// <inheritdoc />
    public MotionOperation MoveLinear(IReadOnlyDictionary<string, double> targetsMm, MotionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(targetsMm);
        var operation = new MotionOperation();
        if (targetsMm.Count == 0)
        {
            operation.Finish(MotionOutcome.Rejected, "이동할 축이 없습니다.");
            return operation;
        }

        if (profile.VelocityMmPerS <= 0 || profile.AccelerationMmPerS2 <= 0 || profile.DecelerationMmPerS2 < 0)
        {
            operation.Finish(MotionOutcome.Rejected, "속도와 가속도는 0보다 커야 합니다.");
            return operation;
        }

        foreach (var name in targetsMm.Keys)
        {
            GetAxis(name); // Unknown names are a programming error, reported the same way as everywhere else.
        }

        // Iterate in the controller's axis order: dictionary order must not influence the trace.
        var deltas = new List<(Axis Axis, double Delta)>();
        foreach (var axis in _axisOrder)
        {
            if (!targetsMm.TryGetValue(axis.Options.Name, out var target))
            {
                continue;
            }

            if (Reject(axis, operation))
            {
                return operation;
            }

            if (target < axis.Options.MinMm || target > axis.Options.MaxMm)
            {
                operation.Finish(MotionOutcome.Rejected, $"{axis.Options.Name}축 목표 {Format(target)}mm가 소프트 리밋을 벗어났습니다.");
                return operation;
            }

            deltas.Add((axis, target - PositionOf(axis)));
        }

        var length = Math.Sqrt(deltas.Sum(d => d.Delta * d.Delta));
        var deceleration = profile.DecelerationMmPerS2 > 0 ? profile.DecelerationMmPerS2 : profile.AccelerationMmPerS2;
        var segment = new TrapezoidProfile(length, profile.VelocityMmPerS, profile.AccelerationMmPerS2, deceleration);
        var directions = new Dictionary<Axis, double>();
        foreach (var (axis, delta) in deltas)
        {
            directions[axis] = length > 0 ? delta / length : 0;
        }

        Begin(directions, segment, operation, AxisStatus.Moving, onDone: null);
        return operation;
    }

    /// <inheritdoc />
    public void Stop(string axis, StopMode mode)
    {
        var target = GetAxis(axis);
        if (target.Move is not { } move)
        {
            return;
        }

        Context.Scheduler.Cancel(move.Completion);
        Context.Scheduler.Cancel(move.FaultStrike);
        var speed = move.Segment.Sample(ElapsedSeconds(move)).Speed;
        FreezeAxes(move);

        if (mode == StopMode.Immediate || speed <= 0 || move.BrakingDeceleration <= 0)
        {
            ClearMove(move, AxisStatus.Idle);
            move.Operation.Finish(MotionOutcome.Stopped, "정지 명령");
            Context.Events.Publish("motion.stopped", axis);
            return;
        }

        var braking = new BrakingSegment(speed, move.BrakingDeceleration);
        var brake = new ActiveMove(move.Directions, braking, move.Operation, Context.Scheduler.Now, 0, null);
        foreach (var moved in move.Directions.Keys)
        {
            moved.Move = brake;
        }

        brake.Completion = Context.Scheduler.After(SimDuration.FromSeconds(braking.DurationSeconds), () =>
        {
            FreezeAxes(brake);
            ClearMove(brake, AxisStatus.Idle);
            brake.Operation.Finish(MotionOutcome.Stopped, "정지 명령");
            Context.Events.Publish("motion.stopped", axis);
        });
    }

    /// <inheritdoc />
    public AxisState GetState(string axis)
    {
        var target = GetAxis(axis);
        var velocity = 0.0;
        if (target.Move is { } move)
        {
            velocity = move.Segment.Sample(ElapsedSeconds(move)).Speed * move.Directions[target];
        }

        return new AxisState(PositionOf(target), velocity, target.Status, target.IsHomed, target.AlarmCode);
    }

    /// <inheritdoc />
    public override void Stop()
    {
        foreach (var axis in _axisOrder)
        {
            Stop(axis.Options.Name, StopMode.Immediate);
        }

        base.Stop();
    }

    /// <inheritdoc />
    public override void Reset()
    {
        foreach (var axis in _axisOrder)
        {
            Stop(axis.Options.Name, StopMode.Immediate);
            axis.Status = AxisStatus.Idle;
            axis.AlarmCode = string.Empty;
        }

        base.Reset();
    }

    /// <inheritdoc />
    public string Execute(string commandId, IReadOnlyDictionary<string, string> arguments)
    {
        static double Number(IReadOnlyDictionary<string, string> args, string key) => double.Parse(args[key], CultureInfo.InvariantCulture);
        MotionOperation operation;
        switch (commandId)
        {
            case "home":
                operation = Home(arguments["axis"]);
                break;
            case "move-abs":
                operation = MoveAbsolute(arguments["axis"], Number(arguments, "position"), new MotionProfile(Number(arguments, "velocity"), Number(arguments, "acceleration")));
                break;
            case "jog":
                var velocity = Number(arguments, "velocity");
                operation = MoveAbsolute(arguments["axis"], GetState(arguments["axis"]).PositionMm + Number(arguments, "distance"), new MotionProfile(velocity, velocity * 5));
                break;
            case "stop":
                Stop(arguments["axis"], StopMode.Decelerate);
                return "정지 명령";
            case "reset":
                Reset();
                return "리셋됨";
            default:
                throw new ArgumentException($"Unknown command '{commandId}'.", nameof(commandId));
        }

        return operation.Outcome == MotionOutcome.Rejected ? "거부: " + operation.Message : "시작됨";
    }

    /// <inheritdoc />
    public override DeviceSnapshot CaptureSnapshot()
    {
        var values = new List<KeyValuePair<string, string>>();
        foreach (var axis in _axisOrder)
        {
            var state = GetState(axis.Options.Name);
            var status = string.IsNullOrEmpty(state.AlarmCode) ? state.Status.ToString() : $"{state.Status}({state.AlarmCode})";
            values.Add(new KeyValuePair<string, string>(
                axis.Options.Name,
                $"{Format(state.PositionMm)} mm, {Format(state.VelocityMmPerS)} mm/s, {status}{(state.IsHomed ? ", 원점완료" : string.Empty)}"));
        }

        return new DeviceSnapshot(Id, Health, values);
    }

    private static string Format(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static void ClearMove(ActiveMove move, AxisStatus status)
    {
        foreach (var axis in move.Directions.Keys)
        {
            axis.Move = null;
            axis.Status = status;
        }
    }

    private Axis GetAxis(string name) =>
        _axes.TryGetValue(name, out var axis) ? axis : throw new KeyNotFoundException($"Device '{Id}' has no axis '{name}'.");

    private double ElapsedSeconds(ActiveMove move) => (Context.Scheduler.Now - move.StartTime).TotalSeconds;

    private double PositionOf(Axis axis)
    {
        if (axis.Move is not { } move)
        {
            return axis.PositionMm;
        }

        return axis.PositionMm + (move.Segment.Sample(ElapsedSeconds(move)).Distance * move.Directions[axis]);
    }

    private void FreezeAxes(ActiveMove move)
    {
        var distance = move.Segment.Sample(ElapsedSeconds(move)).Distance;
        foreach (var (axis, direction) in move.Directions)
        {
            axis.PositionMm += distance * direction;
        }
    }

    private bool Reject(Axis axis, MotionOperation operation)
    {
        if (axis.Status == AxisStatus.Alarm)
        {
            operation.Finish(MotionOutcome.Rejected, $"{axis.Options.Name}축 알람 상태입니다 ({axis.AlarmCode}).");
            return true;
        }

        if (axis.Move is not null)
        {
            operation.Finish(MotionOutcome.Rejected, $"{axis.Options.Name}축이 이미 동작 중입니다.");
            return true;
        }

        if (Health is DeviceHealth.Stopped or DeviceHealth.Faulted)
        {
            operation.Finish(MotionOutcome.Rejected, "컨트롤러가 동작 상태가 아닙니다.");
            return true;
        }

        return false;
    }

    private void Begin(IReadOnlyDictionary<Axis, double> directions, IMotionSegment segment, MotionOperation operation, AxisStatus status, Action? onDone)
    {
        var settle = _options.SettleMs;
        if (Context.Faults.TryFire("settle-delay", out var settleFault))
        {
            settle += settleFault!.Magnitude;
        }

        var move = new ActiveMove(directions, segment, operation, Context.Scheduler.Now, segment.Deceleration, onDone);
        foreach (var axis in directions.Keys)
        {
            axis.Move = move;
            axis.Status = status;
        }

        var names = string.Join(",", directions.Keys.Select(a => a.Options.Name));
        Context.Events.Publish(status == AxisStatus.Homing ? "motion.home" : "motion.start", $"{names} {Format(segment.DurationSeconds * 1000)}ms");

        foreach (var kind in new[] { "servo-alarm", "following-error", "limit-trip" })
        {
            if (Context.Faults.TryFire(kind, out var fault))
            {
                var fraction = fault!.Magnitude is > 0 and < 1 ? fault.Magnitude : 0.5;
                var code = kind switch { "servo-alarm" => "SERVO", "following-error" => "FOLLOWING", _ => "LIMIT" };
                move.FaultStrike = Context.Scheduler.After(SimDuration.FromSeconds(segment.DurationSeconds * fraction), () => StrikeFault(move, code));
                break;
            }
        }

        move.Completion = Context.Scheduler.After(SimDuration.FromSeconds(segment.DurationSeconds) + SimDuration.FromMilliseconds(settle), () =>
        {
            FreezeAxes(move);
            ClearMove(move, AxisStatus.Idle);
            move.OnDone?.Invoke();
            Context.Events.Publish("motion.done", names);
            operation.Finish(MotionOutcome.Completed);
        });
    }

    private void StrikeFault(ActiveMove move, string code)
    {
        Context.Scheduler.Cancel(move.Completion);
        FreezeAxes(move);
        foreach (var axis in move.Directions.Keys)
        {
            axis.Move = null;
            axis.Status = AxisStatus.Alarm;
            axis.AlarmCode = code;
        }

        SetHealth(DeviceHealth.Alarm, code);
        move.Operation.Finish(MotionOutcome.Alarmed, code);
    }

    private void RaiseAlarm(Axis axis, MotionOperation operation, string code)
    {
        axis.Status = AxisStatus.Alarm;
        axis.AlarmCode = code;
        SetHealth(DeviceHealth.Alarm, code);
        operation.Finish(MotionOutcome.Alarmed, code);
    }

    private sealed class Axis(AxisOptions options)
    {
        public AxisOptions Options { get; } = options;

        public double PositionMm { get; set; } = options.InitialMm;

        public AxisStatus Status { get; set; } = AxisStatus.Idle;

        public bool IsHomed { get; set; }

        public string AlarmCode { get; set; } = string.Empty;

        public ActiveMove? Move { get; set; }
    }

    private sealed class ActiveMove(
        IReadOnlyDictionary<Axis, double> directions,
        IMotionSegment segment,
        MotionOperation operation,
        SimTime startTime,
        double brakingDeceleration,
        Action? onDone)
    {
        public IReadOnlyDictionary<Axis, double> Directions { get; } = directions;

        public IMotionSegment Segment { get; } = segment;

        public MotionOperation Operation { get; } = operation;

        public SimTime StartTime { get; } = startTime;

        public double BrakingDeceleration { get; } = brakingDeceleration;

        public Action? OnDone { get; } = onDone;

        public ScheduleHandle Completion { get; set; }

        public ScheduleHandle FaultStrike { get; set; }
    }
}

/// <summary>Plugin entry point for the virtual motion controller.</summary>
public sealed class VirtualMotionDriver : IDriver
{
    /// <summary>The device type id.</summary>
    public const string TypeId = "motion.virtual";

    /// <inheritdoc />
    public DriverManifest Manifest { get; } = new("motion.virtual", "가상 모션 컨트롤러", "0.1.0");

    /// <inheritdoc />
    public IReadOnlyList<DeviceTypeDescriptor> DeviceTypes { get; } =
    [
        new DeviceTypeDescriptor(TypeId, "모션 컨트롤러", DeviceCategory.Motion, new Dimensions3D(800, 600, 500), []),
    ];

    /// <inheritdoc />
    public IVirtualDevice CreateDevice(string typeId, DeviceConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return new VirtualMotionController(config.DeviceId, config.Bind<MotionOptions>());
    }

    /// <inheritdoc />
    public IReadOnlyList<IProtocolFace> CreateFaces(IVirtualDevice device, DeviceConfig config) => [];
}
