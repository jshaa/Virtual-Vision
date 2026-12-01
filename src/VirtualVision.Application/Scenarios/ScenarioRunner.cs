using System.Globalization;
using VirtualVision.Abstractions;
using VirtualVision.Engine;
using VirtualVision.Infrastructure.Localization;
using VirtualVision.Infrastructure.Programs;

namespace VirtualVision.Application.Scenarios;

/// <summary>How a cycle ended.</summary>
public enum CycleStatus
{
    /// <summary>Every step succeeded.</summary>
    Ok,

    /// <summary>A camera reported a result other than the expected one.</summary>
    Ng,

    /// <summary>A step or the cycle exceeded its time limit.</summary>
    Timeout,

    /// <summary>A step failed, such as a rejected move or a device alarm.</summary>
    Failed,

    /// <summary>The abort message arrived, or the run was aborted.</summary>
    Aborted,
}

/// <summary>Timing of one step in one cycle.</summary>
/// <param name="Id">The step's name.</param>
/// <param name="DurationMs">How long it took, in simulation time.</param>
public readonly record struct StepTiming(string Id, double DurationMs);

/// <summary>The outcome of one cycle.</summary>
/// <param name="Index">1-based cycle number.</param>
/// <param name="Status">How it ended.</param>
/// <param name="DurationMs">Cycle time in simulation time, excluding the wait for the cycle's start trigger.</param>
/// <param name="StartTime">When the cycle clock started.</param>
/// <param name="FailedStep">The step that failed, if any.</param>
/// <param name="Failure">Why it failed, if it did.</param>
/// <param name="Steps">Timing of the completed steps.</param>
public sealed record CycleResult(int Index, CycleStatus Status, double DurationMs, SimTime StartTime, string? FailedStep, string? Failure, IReadOnlyList<StepTiming> Steps);

/// <summary>
/// Executes a scenario on the engine thread as a state machine with no async/await, so its ordering is fully determined
/// by the event queue. Every wait goes through a run object that is cancelled when its cycle ends, which is what stops a
/// callback from an aborted cycle ever touching the next one.
/// </summary>
public sealed class ScenarioRunner
{
    /// <summary>The trace source of scenario events.</summary>
    public const string TraceSource = "scenario";

    private readonly SimulationEngine _engine;
    private readonly DeviceHost _host;
    private readonly ScenarioDefinition _scenario;
    private readonly int _cycleCount;
    private readonly Dictionary<string, MessageInbox> _inboxes = new(StringComparer.Ordinal);
    private readonly List<StepRun> _activeRuns = [];
    private readonly Dictionary<string, int> _pendingSignals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Action>> _signalWaiters = new(StringComparer.Ordinal);
    private readonly List<StepTiming> _stepTimings = [];
    private readonly IProgramHost? _programs;
    private readonly Func<string, string, string?>? _refuseLaunch;
    private readonly Dictionary<string, List<string>> _logInboxes = new(StringComparer.Ordinal);

    private int _cycleIndex;
    private bool _inSetup;
    private SimTime _cycleStart;
    private ScheduleHandle _cycleTimeout;
    private bool _inCycle;
    private bool _stopping;
    private string _currentActivity = "대기";

    /// <summary>Creates a runner. Use <see cref="ScenarioValidator"/> first to report problems before anything moves.</summary>
    /// <param name="engine">The engine the devices run on.</param>
    /// <param name="host">The devices.</param>
    /// <param name="scenario">The scenario.</param>
    /// <param name="cycleCount">Overrides the scenario's cycle count.</param>
    /// <param name="programs">Operates the program under test, for launch, ui, waitLog and stopProgram steps.</param>
    /// <param name="refuseLaunch">
    /// Asked before a launch step starts a program (its name and executable): returns why it must not start, which fails the
    /// step, or null to start it. May be called off the engine thread.
    /// </param>
    public ScenarioRunner(SimulationEngine engine, DeviceHost host, ScenarioDefinition scenario, int? cycleCount = null, IProgramHost? programs = null, Func<string, string, string?>? refuseLaunch = null)
    {
        _engine = engine;
        _host = host;
        _scenario = scenario;
        _cycleCount = cycleCount ?? scenario.Cycle.Count;
        _programs = programs;
        _refuseLaunch = refuseLaunch;
    }

    /// <summary>How often a program step looks again at the program, in milliseconds.</summary>
    public const double ProgramPollMs = 200;

    /// <summary>Raised on the engine thread after each cycle.</summary>
    public event Action<CycleResult>? CycleCompleted;

    /// <summary>Raised on the engine thread when the run has ended. The argument is the reason it stopped early, if any.</summary>
    public event Action<string?>? Finished;

    /// <summary>True once the run has ended.</summary>
    public bool IsFinished { get; private set; }

    /// <summary>Number of completed cycles.</summary>
    public int CompletedCycles { get; private set; }

    /// <summary>What the scenario is doing or waiting for, for display and for diagnosing a stall.</summary>
    public string CurrentActivity => _currentActivity;

    /// <summary>Begins the run. Call on the engine thread.</summary>
    public void Start()
    {
        foreach (var device in _host.Devices)
        {
            if (device.GetCapability<IMessageChannel>() is { } channel)
            {
                var inbox = new MessageInbox();
                _inboxes[device.Id] = inbox;
                channel.MessageReceived += message => OnMessage(device.Id, inbox, message);
            }
        }

        if (_programs is not null)
        {
            _programs.ExitedUnexpectedly += OnProgramExitedOffEngine;
            _programs.DialogAnswered += OnDialogAnsweredOffEngine;
        }

        _engine.Publish(TraceSource, "run.start", _scenario.Name);
        if (_scenario.Setup.Count > 0)
        {
            _inSetup = true;
            RunSequence(_scenario.Setup, setup: true, result =>
            {
                _inSetup = false;
                if (result.Status != CycleStatus.Ok)
                {
                    Finish("초기화 실패: " + result.Failure);
                    return;
                }

                BeginNextCycle();
            });
        }
        else
        {
            BeginNextCycle();
        }
    }

    /// <summary>Delivers a signal from an external program to a waitSignal step. Call on the engine thread.</summary>
    /// <param name="name">The signal name.</param>
    public void Signal(string name)
    {
        _engine.Publish(TraceSource, "signal", name);
        if (_signalWaiters.TryGetValue(name, out var waiters) && waiters.Count > 0)
        {
            var waiter = waiters[0];
            waiters.RemoveAt(0);
            waiter();
            return;
        }

        _pendingSignals[name] = _pendingSignals.GetValueOrDefault(name) + 1;
    }

    /// <summary>Ends the run. A running cycle ends as aborted. Call on the engine thread.</summary>
    /// <param name="reason">Why the run is ending.</param>
    public void Abort(string reason)
    {
        if (IsFinished)
        {
            return;
        }

        _stopping = true;
        if (_inCycle)
        {
            EndCycle(CycleStatus.Aborted, null, reason);
        }
        else
        {
            CancelActiveRuns();
            Finish(reason);
        }
    }

    private static string Format(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private void Finish(string? reason)
    {
        if (IsFinished)
        {
            return;
        }

        IsFinished = true;
        _currentActivity = "종료";

        // Whatever ended the run, nothing it started may go on acting on the devices: a failed setup, for one, can leave
        // the other branches of a parallel step running.
        CancelActiveRuns();
        if (_programs is not null)
        {
            _programs.ExitedUnexpectedly -= OnProgramExitedOffEngine;
            _programs.DialogAnswered -= OnDialogAnsweredOffEngine;
        }

        _engine.Publish(TraceSource, "run.end", reason ?? string.Empty);
        Finished?.Invoke(reason);
    }

    private void OnMessage(string deviceId, MessageInbox inbox, string message)
    {
        if (_inCycle && _scenario.AbortOn is { } abort && abort.Device == deviceId && abort.EqualsText == message)
        {
            EndCycle(CycleStatus.Aborted, null, "중단 메시지 수신: " + message);
            return;
        }

        inbox.Add(message);
    }

    private void BeginNextCycle()
    {
        if (_stopping || _cycleIndex >= _cycleCount)
        {
            Finish(null);
            return;
        }

        _cycleIndex++;
        _stepTimings.Clear();
        _inCycle = true;
        _cycleStart = _engine.Now;
        _engine.Publish(TraceSource, "cycle.begin", _cycleIndex.ToString(CultureInfo.InvariantCulture));
        if (!StartsWithTrigger())
        {
            ArmCycleTimeout();
        }

        RunSequence(_scenario.Steps, setup: false, result => EndCycle(result.Status, result.FailedStep, result.Failure));
    }

    private bool StartsWithTrigger() => _scenario.Steps.Exists(s => s.StartsCycle);

    private void ArmCycleTimeout()
    {
        _cycleTimeout = _engine.Schedule(SimDuration.FromMilliseconds(_scenario.Cycle.TimeoutMs), () =>
            EndCycle(CycleStatus.Timeout, _currentActivity, $"사이클 제한 시간 {Format(_scenario.Cycle.TimeoutMs)}ms 초과"));
    }

    private void EndCycle(CycleStatus status, string? failedStep, string? failure)
    {
        if (!_inCycle)
        {
            return;
        }

        _inCycle = false;
        _engine.Cancel(_cycleTimeout);
        CancelActiveRuns();

        var duration = (_engine.Now - _cycleStart).TotalMilliseconds;
        var result = new CycleResult(_cycleIndex, status, duration, _cycleStart, failedStep, failure, [.. _stepTimings]);
        CompletedCycles++;
        var severity = status == CycleStatus.Ok ? SimEventSeverity.Info : SimEventSeverity.Warning;
        _engine.Publish(TraceSource, "cycle.end", $"{_cycleIndex} {status} {Format(duration)}ms {failedStep} {failure}".TrimEnd(), severity);
        CycleCompleted?.Invoke(result);

        if (status != CycleStatus.Ok)
        {
            RecoverAfterFailure();
            if (string.Equals(_scenario.Cycle.OnFailure, "stop", StringComparison.OrdinalIgnoreCase))
            {
                _stopping = true;
            }
        }

        if (_stopping)
        {
            Finish(status == CycleStatus.Ok ? null : "실패로 중단: " + failure);
            return;
        }

        // Always continue from the queue rather than recursing, so very long runs cannot exhaust the stack.
        _engine.Schedule(SimDuration.FromMilliseconds(_scenario.Cycle.IntervalMs), BeginNextCycle);
    }

    private void RecoverAfterFailure()
    {
        foreach (var inbox in _inboxes.Values)
        {
            inbox.Clear();
        }

        foreach (var lines in _logInboxes.Values)
        {
            lines.Clear();
        }

        _pendingSignals.Clear();
        foreach (var device in _host.Devices)
        {
            if (device.Health is DeviceHealth.Alarm or DeviceHealth.Faulted)
            {
                device.Reset();
            }
        }
    }

    private void CancelActiveRuns()
    {
        var runs = _activeRuns.ToArray();
        _activeRuns.Clear();
        foreach (var run in runs)
        {
            run.Cancel();
        }
    }

    private void RunSequence(IReadOnlyList<ScenarioStep> steps, bool setup, Action<SequenceResult> done) => RunStepAt(steps, 0, setup, topLevel: true, unlimited: false, done);

    private void RunStepAt(IReadOnlyList<ScenarioStep> steps, int index, bool setup, bool topLevel, bool unlimited, Action<SequenceResult> done)
    {
        if (index >= steps.Count)
        {
            done(new SequenceResult(CycleStatus.Ok, null, null));
            return;
        }

        var step = steps[index];
        var name = step.Id ?? $"{index + 1}:{step.GetType().Name.Replace("Step", string.Empty, StringComparison.Ordinal)}";
        var started = _engine.Now;
        _currentActivity = name;

        // A cycle's start trigger may wait indefinitely, and so may everything nested inside it.
        var waitsFreely = unlimited || step.StartsCycle;
        var limit = waitsFreely ? null : step.TimeoutMs ?? (double?)_scenario.Cycle.StepTimeoutMs;

        // A step that checks something stays absent lasts that long, so the default limit must not cut it short.
        if (step.TimeoutMs is null && limit is { } defaultLimit && AbsentFor(step) is { } absent)
        {
            limit = Math.Max(defaultLimit, absent + 2000);
        }
        StartStep(step, name, limit, waitsFreely, outcome =>
        {
            if (outcome.Status != CycleStatus.Ok)
            {
                done(new SequenceResult(outcome.Status, name, outcome.Failure));
                return;
            }

            if (topLevel && !setup)
            {
                if (step.StartsCycle)
                {
                    // The cycle clock starts here, so idle time waiting for a part does not count as cycle time.
                    _cycleStart = _engine.Now;
                    ArmCycleTimeout();
                }
                else
                {
                    _stepTimings.Add(new StepTiming(name, (_engine.Now - started).TotalMilliseconds));
                }
            }

            RunStepAt(steps, index + 1, setup, topLevel, unlimited, done);
        });
    }

    private void StartStep(ScenarioStep step, string name, double? limitMs, bool unlimited, Action<StepOutcome> done)
    {
        var run = new StepRun(this, done);
        _activeRuns.Add(run);
        Execute(step, run, unlimited);

        // Armed after the work started, so a step finishing exactly at its limit passes.
        if (limitMs is { } limit && !run.IsDone)
        {
            var handle = _engine.Schedule(SimDuration.FromMilliseconds(limit), () =>
                run.Complete(new StepOutcome(CycleStatus.Timeout, $"{name}: 제한 시간 {Format(limit)}ms 초과")));
            run.OnCleanup(() => _engine.Cancel(handle));
        }
    }

    private void Execute(ScenarioStep step, StepRun run, bool unlimited)
    {
        switch (step)
        {
            case DelayStep s:
                var delay = _engine.Schedule(SimDuration.FromMilliseconds(s.Ms), run.Succeed);
                run.OnCleanup(() => _engine.Cancel(delay));
                break;
            case SetTagStep { Text: { } text } s:
                _host.GetCapability<IPlcText>(s.Device).WriteText(s.Tag, text);
                run.Succeed();
                break;
            case SetTagStep s:
                _host.GetCapability<IPlcMemory>(s.Device).WriteTag(s.Tag, s.Value);
                run.Succeed();
                break;
            case WaitTagStep s:
                ExecuteWaitTag(s, run);
                break;
            case TriggerStep s:
                ExecuteTrigger(s, run);
                break;
            case HomeStep s:
                FollowMotion(_host.GetCapability<IMotionController>(s.Device).Home(s.Axis), run);
                break;
            case MoveStep s:
                FollowMotion(_host.GetCapability<IMotionController>(s.Device).MoveLinear(s.Targets, new MotionProfile(s.VelocityMmPerS, s.AccelerationMmPerS2)), run);
                break;
            case SetIoStep s:
                var io = _host.GetCapability<IDigitalIo>(s.Device);
                if (s.Output)
                {
                    io.SetOutput(s.Channel, s.Level);
                }
                else
                {
                    io.SetInput(s.Channel, s.Level);
                }

                run.Succeed();
                break;
            case WaitIoStep s:
                ExecuteWaitIo(s, run);
                break;
            case SendStep s:
                if (_host.GetCapability<IMessageChannel>(s.Device).Send(s.Payload))
                {
                    run.Succeed();
                }
                else
                {
                    run.Complete(new StepOutcome(CycleStatus.Failed, $"{s.Device}: 연결된 상대가 없어 '{s.Payload}'를 보낼 수 없습니다."));
                }

                break;
            case WaitMessageStep s:
                ExecuteWaitMessage(s, run);
                break;
            case InjectStep s:
                _host.GetCapability<IMessageChannel>(s.Device).InjectInbound(s.Payload);
                run.Succeed();
                break;
            case WaitSignalStep s:
                ExecuteWaitSignal(s, run);
                break;
            case FaultStep s:
                if (s.OnlyInCycle is null || s.OnlyInCycle == _cycleIndex)
                {
                    _host.Faults(s.Device).Arm(new FaultSpec(s.Kind, s.Probability, s.Count, s.Magnitude, s.Text));
                }

                run.Succeed();
                break;
            case ParallelStep s:
                ExecuteParallel(s, run, unlimited);
                break;
            case LaunchStep s:
                ExecuteLaunch(s, run);
                break;
            case UiStep s:
                _engine.Publish(TraceSource, "program.ui", $"{s.Program} {s.Action} {s.Control}");
                CallProgram(run, () =>
                {
                    if (string.Equals(s.Action, "setText", StringComparison.OrdinalIgnoreCase))
                    {
                        _programs!.SetText(s.Program, s.Control, s.Text ?? string.Empty);
                    }
                    else
                    {
                        _programs!.Click(s.Program, s.Control);
                    }

                    return true;
                }, _ => run.Succeed());
                break;
            case WaitLogStep s:
                ExecuteWaitLog(s, run);
                break;
            case StopProgramStep s:
                CallProgram(run, () => _programs!.Stop(s.Program, s.Force, (int)s.WaitMs), closed =>
                {
                    _engine.Publish(TraceSource, "program.stop", $"{s.Program} {(closed ? "closed" : s.Force ? "killed" : "still-running")}");
                    if (closed || s.Force)
                    {
                        run.Succeed();
                    }
                    else
                    {
                        run.Complete(new StepOutcome(CycleStatus.Failed, $"{s.Program}: {Format(s.WaitMs)}ms 안에 닫히지 않았습니다."));
                    }
                });
                break;
            default:
                throw new NotSupportedException($"Unknown step type {step.GetType().Name}.");
        }
    }

    // Program calls can block on a busy target window, so a real host is called off the engine thread and the answer comes
    // back through the queue; a step that ended meanwhile (time limit, cycle abort) ignores it.
    private void CallProgram<T>(StepRun run, Func<T> work, Action<T> then)
    {
        void Deliver(Exception? error, T result)
        {
            if (run.IsDone)
            {
                return;
            }

            if (error is not null)
            {
                var message = error is ProgramControlException ? error.Message : $"{error.GetType().Name}: {error.Message}";
                run.Complete(new StepOutcome(CycleStatus.Failed, message));
                return;
            }

            then(result);
        }

        if (!_programs!.CallsMayBlock)
        {
            T result;
            try
            {
                result = work();
            }
            catch (Exception ex) when (ex is ProgramControlException or IOException or InvalidOperationException)
            {
                Deliver(ex, default!);
                return;
            }

            Deliver(null, result);
            return;
        }

        Task.Run(work).ContinueWith(
            task => _engine.Post(() => Deliver(task.Exception?.InnerException, task.IsCompletedSuccessfully ? task.Result : default!)),
            CancellationToken.None,
            TaskContinuationOptions.None,
            TaskScheduler.Default);
    }

    // One slot per step, so a long wait polls without piling up cleanups.
    private PollSlot NewPollSlot(StepRun run)
    {
        var slot = new PollSlot();
        run.OnCleanup(() => _engine.Cancel(slot.Handle));
        return slot;
    }

    private void PollProgram(PollSlot slot, StepRun run, Action tick) =>
        slot.Handle = _engine.Schedule(SimDuration.FromMilliseconds(ProgramPollMs), () =>
        {
            if (!run.IsDone)
            {
                tick();
            }
        });

    private string ResolvePath(string path) =>
        System.IO.Path.IsPathRooted(path) || _scenario.BaseDirectory is null ? path : System.IO.Path.Combine(_scenario.BaseDirectory, path);

    private void ExecuteLaunch(LaunchStep s, StepRun run)
    {
        _engine.Publish(TraceSource, "program.launch", s.Program);
        var path = ResolvePath(s.Path);
        var directory = s.WorkingDirectory is { Length: > 0 } wd ? ResolvePath(wd) : null;
        foreach (var key in _logInboxes.Keys.Where(k => k.StartsWith(s.Program + "|", StringComparison.Ordinal)).ToList())
        {
            _logInboxes.Remove(key);
        }

        var slot = NewPollSlot(run);
        void WaitForWindow() => CallProgram(run, () => _programs!.GetState(s.Program), state =>
        {
            if (state.Exited)
            {
                run.Complete(new StepOutcome(CycleStatus.Failed, $"{s.Program}: 시작 중에 종료됨 (종료 코드 {state.ExitCode})"));
            }
            else if (state.HasWindow)
            {
                _engine.Publish(TraceSource, "program.ready", s.Program);
                run.Succeed();
            }
            else
            {
                PollProgram(slot, run, WaitForWindow);
            }
        });

        CallProgram(run, () =>
        {
            // Checked where the launch happens, off the engine thread when calls may block: it may read the program's files.
            if (_refuseLaunch?.Invoke(s.Program, path) is { } refused)
            {
                throw new ProgramControlException(refused);
            }

            var id = _programs!.Launch(s.Program, path, s.Arguments, directory, s.Environment);
            if (s.Dialogs is { Count: > 0 } dialogs)
            {
                _programs.AnswerDialogs(s.Program, dialogs);
            }

            return id;
        }, _ =>
        {
            if (s.WaitForWindow == false)
            {
                _engine.Publish(TraceSource, "program.ready", s.Program);
                run.Succeed();
                return;
            }

            WaitForWindow();
        });
    }

    private static double? AbsentFor(ScenarioStep step) => step switch
    {
        WaitLogStep { AbsentForMs: { } ms } => ms,
        WaitMessageStep { AbsentForMs: { } ms } => ms,
        _ => null,
    };

    private void OnDialogAnsweredOffEngine(string program, string dialog, string button) =>
        _engine.Post(() => _engine.Publish(TraceSource, "program.dialog", $"{program} [{dialog}] {button}"));

    private void ExecuteWaitLog(WaitLogStep s, StepRun run)
    {
        var source = new LogSource(s.Control, s.File, s.Encoding);
        var key = s.Program + "|" + source.Key;
        if (!_logInboxes.TryGetValue(key, out var lines))
        {
            lines = [];
            _logInboxes[key] = lines;
        }

        bool TryTake()
        {
            var index = lines.FindIndex(line => line.Contains(s.Contains, StringComparison.Ordinal));
            if (index < 0)
            {
                return false;
            }

            _engine.Publish(TraceSource, "program.log", $"{s.Program} {lines[index]}");
            lines.RemoveRange(0, index + 1);
            return true;
        }

        var slot = NewPollSlot(run);
        var started = _engine.Now;
        void Read() => CallProgram(run, () => (Lines: _programs!.ReadNewLogLines(s.Program, source), State: _programs.GetState(s.Program)), read =>
        {
            lines.AddRange(read.Lines);
            if (s.AbsentForMs is { } absentMs)
            {
                var index = lines.FindIndex(line => line.Contains(s.Contains, StringComparison.Ordinal));
                if (index >= 0)
                {
                    _engine.Publish(TraceSource, "program.log", $"{s.Program} {lines[index]}");
                    run.Complete(new StepOutcome(CycleStatus.Failed, $"{s.Program}: 나오면 안 되는 로그가 나왔습니다: {lines[index]}"));
                }
                else if ((_engine.Now - started).TotalMilliseconds >= absentMs || read.State.Exited)
                {
                    run.Succeed();
                }
                else
                {
                    PollProgram(slot, run, Read);
                }

                return;
            }

            if (TryTake())
            {
                run.Succeed();
            }
            else if (read.State.Exited)
            {
                run.Complete(new StepOutcome(CycleStatus.Failed, $"{s.Program}: 프로그램이 종료되어 로그 '{s.Contains}'를 기다릴 수 없습니다."));
            }
            else
            {
                PollProgram(slot, run, Read);
            }
        });

        if (s.AbsentForMs is null && TryTake())
        {
            run.Succeed();
            return;
        }

        Read();
    }

    private void OnProgramExitedOffEngine(string name, int exitCode) => _engine.Post(() => OnProgramExited(name, exitCode));

    private void OnProgramExited(string name, int exitCode)
    {
        if (IsFinished)
        {
            return;
        }

        var failure = $"대상 프로그램 '{name}'이 예기치 않게 종료됨 (종료 코드 {exitCode})";
        _engine.Publish(TraceSource, "program.exited", $"{name} {exitCode}", SimEventSeverity.Warning);
        if (_inCycle)
        {
            EndCycle(CycleStatus.Failed, _currentActivity, failure);
        }
        else if (_inSetup)
        {
            _inSetup = false;
            CancelActiveRuns();
            Finish("초기화 실패: " + failure);
        }
    }

    private void ExecuteWaitTag(WaitTagStep s, StepRun run)
    {
        if (s.HasTextCondition)
        {
            ExecuteWaitText(s, run);
            return;
        }

        var plc = _host.GetCapability<IPlcMemory>(s.Device);
        if (s.Holds(plc.ReadTag(s.Tag)))
        {
            run.Succeed();
            return;
        }

        void OnChanged(string tag, double value)
        {
            if (tag == s.Tag && s.Holds(value))
            {
                run.Succeed();
            }
        }

        plc.TagChanged += OnChanged;
        run.OnCleanup(() => plc.TagChanged -= OnChanged);
    }

    private void ExecuteWaitText(WaitTagStep s, StepRun run)
    {
        var plc = _host.GetCapability<IPlcText>(s.Device);
        if (s.Holds(plc.ReadText(s.Tag)))
        {
            run.Succeed();
            return;
        }

        void OnChanged(string tag, string text)
        {
            if (tag == s.Tag && s.Holds(text))
            {
                run.Succeed();
            }
        }

        plc.TextChanged += OnChanged;
        run.OnCleanup(() => plc.TextChanged -= OnChanged);
    }

    private void ExecuteTrigger(TriggerStep s, StepRun run)
    {
        var camera = _host.GetCapability<ICamera>(s.Device);

        void OnFrame(CameraFrame frame)
        {
            var result = frame.Result == InspectionResult.Ok ? "ok" : "ng";
            if (s.Expect is not null && !string.Equals(s.Expect, result, StringComparison.OrdinalIgnoreCase))
            {
                run.Complete(new StepOutcome(CycleStatus.Ng, $"{s.Device}: 검사 결과 {result}, 기대값 {s.Expect}"));
                return;
            }

            run.Succeed();
        }

        camera.FrameReady += OnFrame;
        run.OnCleanup(() => camera.FrameReady -= OnFrame);
        if (!camera.Trigger())
        {
            run.Complete(new StepOutcome(CycleStatus.Failed, $"{s.Device}: 트리거가 거부되었습니다."));
        }
    }

    private static void FollowMotion(MotionOperation operation, StepRun run)
    {
        operation.OnFinished(finished =>
        {
            if (finished.Outcome == MotionOutcome.Completed)
            {
                run.Succeed();
            }
            else
            {
                run.Complete(new StepOutcome(CycleStatus.Failed, $"모션 {finished.Outcome}: {finished.Message}"));
            }
        });
    }

    private void ExecuteWaitIo(WaitIoStep s, StepRun run)
    {
        var io = _host.GetCapability<IDigitalIo>(s.Device);
        if ((s.Output ? io.ReadOutput(s.Channel) : io.ReadInput(s.Channel)) == s.Level)
        {
            run.Succeed();
            return;
        }

        void OnChanged(bool isOutput, int channel, bool level)
        {
            if (isOutput == s.Output && channel == s.Channel && level == s.Level)
            {
                run.Succeed();
            }
        }

        io.LevelChanged += OnChanged;
        run.OnCleanup(() => io.LevelChanged -= OnChanged);
    }

    private void ExecuteWaitMessage(WaitMessageStep s, StepRun run)
    {
        var inbox = _inboxes[s.Device];
        var pattern = s.Pattern();
        bool Take(string? alternative)
        {
            try
            {
                return pattern is null ? inbox.TryTake(s.EqualsText, alternative) : inbox.TryTakeMatching(pattern);
            }
            catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
            {
                run.Complete(new StepOutcome(CycleStatus.Failed, $"{s.Device}: 정규식 검사가 너무 오래 걸립니다: {s.Matches}"));
                return false;
            }
        }

        if (s.AbsentForMs is { } absentMs)
        {
            void Refuse()
            {
                if (Take(null))
                {
                    run.Complete(new StepOutcome(CycleStatus.Failed, $"{s.Device}: 오면 안 되는 메시지가 왔습니다: {s.Describe()}"));
                }
            }

            Refuse();
            if (run.IsDone)
            {
                return;
            }

            inbox.Arrived += Refuse;
            run.OnCleanup(() => inbox.Arrived -= Refuse);
            var done = _engine.Schedule(SimDuration.FromMilliseconds(absentMs), run.Succeed);
            run.OnCleanup(() => _engine.Cancel(done));
            return;
        }

        bool TryComplete()
        {
            var taken = Take(s.AlsoCompletedBy);
            if (taken)
            {
                run.Succeed();
            }

            return taken;
        }

        if (!TryComplete() && !run.IsDone)
        {
            inbox.Arrived += TryCheck;
            run.OnCleanup(() => inbox.Arrived -= TryCheck);
        }

        void TryCheck() => TryComplete();
    }

    private void ExecuteWaitSignal(WaitSignalStep s, StepRun run)
    {
        if (_pendingSignals.GetValueOrDefault(s.Name) > 0)
        {
            _pendingSignals[s.Name]--;
            run.Succeed();
            return;
        }

        if (!_signalWaiters.TryGetValue(s.Name, out var waiters))
        {
            waiters = [];
            _signalWaiters[s.Name] = waiters;
        }

        Action waiter = run.Succeed;
        waiters.Add(waiter);
        run.OnCleanup(() => waiters.Remove(waiter));
    }

    private void ExecuteParallel(ParallelStep s, StepRun run, bool unlimited)
    {
        var remaining = s.Branches.Count;
        if (remaining == 0)
        {
            run.Succeed();
            return;
        }

        foreach (var branch in s.Branches)
        {
            RunStepAt(branch, 0, setup: false, topLevel: false, unlimited, result =>
            {
                if (result.Status != CycleStatus.Ok)
                {
                    run.Complete(new StepOutcome(result.Status, result.Failure));
                    return;
                }

                if (--remaining == 0)
                {
                    run.Succeed();
                }
            });

            if (run.IsDone)
            {
                return;
            }
        }
    }

    private readonly record struct StepOutcome(CycleStatus Status, string? Failure);

    private sealed class PollSlot
    {
        public ScheduleHandle Handle { get; set; }
    }

    private readonly record struct SequenceResult(CycleStatus Status, string? FailedStep, string? Failure);

    /// <summary>Keeps messages that arrive before anything waits for them.</summary>
    private sealed class MessageInbox
    {
        private readonly List<string> _messages = [];

        public event Action? Arrived;

        public void Add(string message)
        {
            _messages.Add(message);
            Arrived?.Invoke();
        }

        public void Clear() => _messages.Clear();

        /// <summary>Takes the first message that passes a test, and those before it.</summary>
        public bool TryTakeMatching(Func<string, bool> test)
        {
            var index = _messages.FindIndex(m => test(m));
            if (index < 0)
            {
                return false;
            }

            _messages.RemoveRange(0, index + 1);
            return true;
        }

        /// <summary>Takes the wanted message, or reports an "also completed by" message without consuming it.</summary>
        public bool TryTake(string wanted, string? alternative)
        {
            for (var i = 0; i < _messages.Count; i++)
            {
                if (_messages[i] == wanted)
                {
                    _messages.RemoveRange(0, i + 1);
                    return true;
                }

                if (alternative is not null && _messages[i] == alternative)
                {
                    _messages.RemoveRange(0, i);
                    return true;
                }
            }

            return false;
        }
    }

    private sealed class StepRun(ScenarioRunner owner, Action<StepOutcome> done)
    {
        private readonly List<Action> _cleanups = [];

        public bool IsDone { get; private set; }

        public void OnCleanup(Action cleanup)
        {
            if (IsDone)
            {
                cleanup();
            }
            else
            {
                _cleanups.Add(cleanup);
            }
        }

        public void Succeed() => Complete(new StepOutcome(CycleStatus.Ok, null));

        public void Complete(StepOutcome outcome)
        {
            if (IsDone)
            {
                return;
            }

            Release();
            owner._activeRuns.Remove(this);
            done(outcome);
        }

        public void Cancel()
        {
            if (!IsDone)
            {
                Release();
            }
        }

        private void Release()
        {
            IsDone = true;
            foreach (var cleanup in _cleanups)
            {
                cleanup();
            }

            _cleanups.Clear();
        }
    }
}

/// <summary>Finds scenario mistakes before a run starts, naming the step and the missing device, tag or axis.</summary>
public static class ScenarioValidator
{
    /// <summary>Checks a scenario against the devices of a run.</summary>
    /// <param name="scenario">The scenario.</param>
    /// <param name="host">The devices.</param>
    /// <param name="programs">Operates the program under test; null where program steps cannot run (simulation time).</param>
    /// <returns>Every problem found, empty when valid.</returns>
    public static IReadOnlyList<string> Validate(ScenarioDefinition scenario, DeviceHost host, IProgramHost? programs = null)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(host);
        var errors = new List<string>();
        if (scenario.Steps.Count == 0)
        {
            errors.Add(Loc.T("시나리오에 단계가 없습니다."));
        }

        if (scenario.Cycle.Count < 0)
        {
            errors.Add(Loc.T("사이클 수는 음수일 수 없습니다."));
        }

        if (scenario.Steps.Count(s => s.StartsCycle) > 1)
        {
            errors.Add(Loc.T("startsCycle은 한 단계에만 지정할 수 있습니다."));
        }

        CheckAll(scenario.Setup, host, errors);
        CheckAll(scenario.Steps, host, errors);
        if (scenario.AbortOn is { } abort)
        {
            Capability<IMessageChannel>(abort.Device, "abortOn", host, errors);
        }

        CheckPrograms(scenario, programs, errors);
        return errors;
    }

    private static IEnumerable<ScenarioStep> Flatten(IEnumerable<ScenarioStep> steps) =>
        steps.SelectMany(step => step is ParallelStep parallel ? parallel.Branches.SelectMany(Flatten).Prepend(step) : [step]);

    private static void CheckPrograms(ScenarioDefinition scenario, IProgramHost? programs, List<string> errors)
    {
        var steps = Flatten(scenario.Setup.Concat(scenario.Steps)).OfType<ProgramStep>().ToList();
        if (steps.Count == 0)
        {
            return;
        }

        if (programs is null)
        {
            errors.Add(Loc.T("대상 프로그램 단계(launch, ui, waitLog, stopProgram)는 실시간 실행(vv serve --mode realtime 또는 화면의 실행)에서만 쓸 수 있습니다."));
        }

        var launched = steps.OfType<LaunchStep>().Select(s => s.Program).ToHashSet(StringComparer.Ordinal);
        foreach (var step in steps)
        {
            var name = step.Id ?? step.GetType().Name;
            if (string.IsNullOrWhiteSpace(step.Program))
            {
                errors.Add(Loc.F("{0}: program(프로그램 이름)이 없습니다.", name));
                continue;
            }

            switch (step)
            {
                case LaunchStep s:
                    if (string.IsNullOrWhiteSpace(s.Path))
                    {
                        errors.Add(Loc.F("{0}: path(실행 파일)가 없습니다.", name));
                    }

                    foreach (var key in s.Environment?.Keys ?? Enumerable.Empty<string>())
                    {
                        if (string.IsNullOrWhiteSpace(key) || key.Contains('=', StringComparison.Ordinal) || key.Contains('\0', StringComparison.Ordinal))
                        {
                            errors.Add(Loc.F("{0}: 환경 변수 이름이 올바르지 않습니다: '{1}'", name, key));
                        }
                    }

                    break;
                case UiStep s:
                    if (!string.Equals(s.Action, "click", StringComparison.OrdinalIgnoreCase) && !string.Equals(s.Action, "setText", StringComparison.OrdinalIgnoreCase))
                    {
                        errors.Add(Loc.F("{0}: action은 click 또는 setText여야 합니다: {1}", name, s.Action));
                    }

                    if (string.IsNullOrWhiteSpace(s.Control))
                    {
                        errors.Add(Loc.F("{0}: control(조작할 컨트롤)이 없습니다.", name));
                    }

                    if (string.Equals(s.Action, "setText", StringComparison.OrdinalIgnoreCase) && s.Text is null)
                    {
                        errors.Add(Loc.F("{0}: setText에는 text가 필요합니다.", name));
                    }

                    break;
                case WaitLogStep { AbsentForMs: <= 0 }:
                    errors.Add(Loc.F("{0}: absentForMs는 0보다 커야 합니다.", name));
                    break;
                case WaitLogStep s:
                    if (string.IsNullOrEmpty(s.Contains))
                    {
                        errors.Add(Loc.F("{0}: contains(기다릴 문구)가 없습니다.", name));
                    }

                    if (string.IsNullOrEmpty(s.Control) == string.IsNullOrEmpty(s.File))
                    {
                        errors.Add(Loc.F("{0}: 로그 위치는 control과 file 중 하나만 지정합니다.", name));
                    }

                    break;
            }

            if (step is not LaunchStep && !launched.Contains(step.Program))
            {
                errors.Add(Loc.F("{0}: 프로그램 '{1}'을 시작하는 launch 단계가 없습니다.", name, step.Program));
            }
        }
    }

    private static void CheckAll(IEnumerable<ScenarioStep> steps, DeviceHost host, List<string> errors)
    {
        foreach (var step in steps)
        {
            Check(step, host, errors);
        }
    }

    private static TCapability? Capability<TCapability>(string device, string step, DeviceHost host, List<string> errors) where TCapability : class
    {
        var found = host.Devices.FirstOrDefault(d => d.Id == device);
        if (found is null)
        {
            errors.Add(Loc.F("{0}: 디바이스 '{1}'가 프로젝트에 없습니다.", step, device));
            return null;
        }

        var capability = found.GetCapability<TCapability>();
        if (capability is null)
        {
            errors.Add(Loc.F("{0}: 디바이스 '{1}'는 {2} 기능을 지원하지 않습니다.", step, device, typeof(TCapability).Name));
        }

        return capability;
    }

    private static void Check(ScenarioStep step, DeviceHost host, List<string> errors)
    {
        var name = step.Id ?? step.GetType().Name;
        switch (step)
        {
            case SetTagStep s:
                CheckTagKind(CheckTag(Capability<IPlcMemory>(s.Device, name, host, errors), s.Tag, name, errors), s.Tag, s.Text is not null, name, errors);
                break;
            case WaitTagStep s:
                if (!s.HasTextCondition && !s.HasNumericCondition)
                {
                    errors.Add(Loc.F("{0}: 기다릴 조건이 없습니다. equalsValue, atLeast, equalsText 등을 하나 이상 쓰세요.", name));
                }

                if (s.HasTextCondition && s.HasNumericCondition)
                {
                    errors.Add(Loc.F("{0}: 숫자 조건과 문자열 조건을 함께 쓸 수 없습니다.", name));
                }

                if (s.AtLeast is { } atLeast && s.AtMost is { } atMost && atLeast > atMost)
                {
                    errors.Add(Loc.F("{0}: atLeast가 atMost보다 큽니다.", name));
                }

                CheckTagKind(CheckTag(Capability<IPlcMemory>(s.Device, name, host, errors), s.Tag, name, errors), s.Tag, s.HasTextCondition, name, errors);
                break;
            case TriggerStep s:
                Capability<ICamera>(s.Device, name, host, errors);
                break;
            case HomeStep s:
                CheckAxis(Capability<IMotionController>(s.Device, name, host, errors), s.Axis, name, errors);
                break;
            case MoveStep s:
                var motion = Capability<IMotionController>(s.Device, name, host, errors);
                foreach (var axis in s.Targets.Keys)
                {
                    CheckAxis(motion, axis, name, errors);
                }

                break;
            case SetIoStep s:
                CheckIo(Capability<IDigitalIo>(s.Device, name, host, errors), s.Channel, s.Output, name, errors);
                break;
            case WaitIoStep s:
                CheckIo(Capability<IDigitalIo>(s.Device, name, host, errors), s.Channel, s.Output, name, errors);
                break;
            case SendStep s:
                Capability<IMessageChannel>(s.Device, name, host, errors);
                break;
            case WaitMessageStep s:
                Capability<IMessageChannel>(s.Device, name, host, errors);
                if (new[] { s.StartsWith, s.Contains, s.Matches }.Count(p => p is { Length: > 0 }) > 1)
                {
                    errors.Add(Loc.F("{0}: startsWith, contains, matches 중 하나만 쓰세요.", name));
                }

                if (s.Matches is { Length: > 0 } pattern)
                {
                    try
                    {
                        _ = new System.Text.RegularExpressions.Regex(pattern, System.Text.RegularExpressions.RegexOptions.CultureInvariant, WaitMessageStep.MatchTimeout);
                    }
                    catch (ArgumentException ex)
                    {
                        errors.Add(Loc.F("{0}: 정규식이 올바르지 않습니다: {1}", name, ex.Message));
                    }
                }

                break;
            case InjectStep s:
                Capability<IMessageChannel>(s.Device, name, host, errors);
                break;
            case FaultStep s:
                if (host.Devices.All(d => d.Id != s.Device))
                {
                    errors.Add(Loc.F("{0}: 디바이스 '{1}'가 프로젝트에 없습니다.", name, s.Device));
                }

                break;
            case ParallelStep s:
                foreach (var branch in s.Branches)
                {
                    CheckAll(branch, host, errors);
                }

                break;
        }
    }

    private static IPlcMemory? CheckTag(IPlcMemory? plc, string tag, string step, List<string> errors)
    {
        if (plc is not null && !plc.TagNames.Contains(tag))
        {
            errors.Add(Loc.F("{0}: 태그 '{1}'가 없습니다.", step, tag));
            return null;
        }

        return plc;
    }

    private static void CheckTagKind(IPlcMemory? plc, string tag, bool asText, string step, List<string> errors)
    {
        if (plc is null)
        {
            return;
        }

        var isText = plc is IPlcText text && text.IsText(tag);
        if (asText && !isText)
        {
            errors.Add(Loc.F("{0}: 태그 '{1}'는 문자열 태그가 아닙니다. 숫자 값(value, equalsValue 등)을 쓰세요.", step, tag));
        }
        else if (!asText && isText)
        {
            errors.Add(Loc.F("{0}: 태그 '{1}'는 문자열 태그입니다. 문자열 값(text, equalsText, startsWith, contains)을 쓰세요.", step, tag));
        }
    }

    private static void CheckAxis(IMotionController? motion, string axis, string step, List<string> errors)
    {
        if (motion is not null && !motion.Axes.Contains(axis))
        {
            errors.Add(Loc.F("{0}: 축 '{1}'가 없습니다.", step, axis));
        }
    }

    private static void CheckIo(IDigitalIo? io, int channel, bool output, string step, List<string> errors)
    {
        if (io is not null && (channel < 0 || channel >= (output ? io.OutputCount : io.InputCount)))
        {
            errors.Add(Loc.F("{0}: 채널 {1}이 범위를 벗어났습니다.", step, channel));
        }
    }
}
