using VirtualVision.Abstractions;
using VirtualVision.Engine;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.Application.Rules;

/// <summary>
/// Runs a project's rules for as long as its session lives. Everything happens on the engine thread through the engine's
/// own scheduling, so runs with rules stay deterministic: the same project, scenario and seed give the same trace.
/// </summary>
public sealed class RuleRunner
{
    /// <summary>The trace source of rule events.</summary>
    public const string TraceSource = "rules";

    /// <summary>How many rules may fire one another without a delay before the chain is stopped as a loop.</summary>
    public const int MaxChainDepth = 32;

    /// <summary>
    /// How many times one rule may fire at the same simulated instant before it is stopped as a loop. A zero-length delay
    /// ends the synchronous chain that <see cref="MaxChainDepth"/> counts, so a loop through one would otherwise keep the
    /// clock from ever moving and no time limit would end the run.
    /// </summary>
    public const int MaxFiresPerInstant = 1000;

    private readonly SimulationEngine _engine;
    private readonly DeviceHost _host;
    private readonly List<RuleDefinition> _rules;
    private readonly Dictionary<RuleDefinition, (SimTime At, int Count)> _fires = [];
    private readonly HashSet<RuleDefinition> _stopped = [];
    private int _depth;

    /// <summary>Creates the runner. Call <see cref="Start"/> to begin.</summary>
    /// <param name="engine">The engine.</param>
    /// <param name="host">The devices, already validated against the rules with <see cref="Validate"/>.</param>
    /// <param name="rules">The project's rules; disabled ones are skipped.</param>
    public RuleRunner(SimulationEngine engine, DeviceHost host, IEnumerable<RuleDefinition> rules)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(rules);
        _engine = engine;
        _host = host;
        _rules = rules.Where(r => r.Enabled).ToList();
    }

    /// <summary>The rules that run.</summary>
    public IReadOnlyList<RuleDefinition> Rules => _rules;

    /// <summary>
    /// Subscribes the triggers. Call on the engine thread, or while the engine is not yet running. Conditions already true
    /// now do not fire; only changes from here on do.
    /// </summary>
    public void Start()
    {
        foreach (var rule in _rules)
        {
            switch (rule.When)
            {
                case TagTrigger t when t.IsText:
                    WatchText(rule, t);
                    break;
                case TagTrigger t:
                    WatchTag(rule, t);
                    break;
                case IoTrigger t:
                    WatchIo(rule, t);
                    break;
                case MessageTrigger t:
                    WatchMessages(rule, t);
                    break;
                case EveryTrigger t:
                    Repeat(rule, SimDuration.FromMilliseconds(t.Ms));
                    break;
            }
        }
    }

    /// <summary>Checks rules against the project's devices.</summary>
    /// <param name="rules">The rules.</param>
    /// <param name="host">The devices.</param>
    /// <returns>Every problem found, in terms the user can act on; empty when the rules can run.</returns>
    public static IReadOnlyList<string> Validate(IReadOnlyList<RuleDefinition> rules, DeviceHost host)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(host);
        var errors = new List<string>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            var name = string.IsNullOrWhiteSpace(rule.Id) ? Loc.F("규칙 {0}", i + 1) : Loc.F("규칙 '{0}'", rule.Id);
            void Add(string problem) => errors.Add(name + ": " + problem);
            if (string.IsNullOrWhiteSpace(rule.Id))
            {
                Add(Loc.T("id(이름)가 없습니다."));
            }
            else if (!ids.Add(rule.Id))
            {
                Add(Loc.T("같은 id의 규칙이 이미 있습니다."));
            }

            if (!rule.Enabled)
            {
                continue;
            }

            if (rule.DelayMs < 0 || !double.IsFinite(rule.DelayMs))
            {
                Add(Loc.T("delayMs는 0 이상이어야 합니다."));
            }

            CheckTrigger(rule.When, host, Add);
            if (rule.Then.Count == 0)
            {
                Add(Loc.T("then(동작)이 없습니다."));
            }

            foreach (var action in rule.Then)
            {
                CheckAction(action, host, Add);
            }
        }

        return errors;
    }

    private static void CheckTrigger(RuleTrigger? trigger, DeviceHost host, Action<string> add)
    {
        switch (trigger)
        {
            case null:
                add(Loc.T("when(조건)이 없습니다."));
                break;
            case TagTrigger t:
                if (!t.HasCondition)
                {
                    add(Loc.T("태그 조건에 비교할 값(equalsValue, atLeast, equalsText 등)이 없습니다."));
                }
                else if (t.IsText && (t.EqualsValue ?? t.AtLeast ?? t.AtMost ?? t.NotEquals) is not null || t.IsText && (t.BitsSet ?? t.BitsClear) is not null)
                {
                    add(Loc.T("숫자 조건과 문자열 조건을 함께 쓸 수 없습니다."));
                }

                CheckTag(host, t.Device, t.Tag, t.IsText, add);
                break;
            case IoTrigger t:
                CheckIo(host, t.Device, t.Channel, t.Output, add);
                break;
            case MessageTrigger t:
                Capability<IMessageChannel>(host, t.Device, add);
                if (t.PatternCount != 1)
                {
                    add(Loc.T("메시지 조건에는 equals, startsWith, contains, matches 중 하나만 쓰세요."));
                }
                else if (t.Matches is { Length: > 0 } pattern)
                {
                    try
                    {
                        _ = new System.Text.RegularExpressions.Regex(pattern, System.Text.RegularExpressions.RegexOptions.CultureInvariant, MessageTrigger.MatchTimeout);
                    }
                    catch (ArgumentException ex)
                    {
                        add(Loc.F("정규식이 올바르지 않습니다: {0}", ex.Message));
                    }
                }

                break;
            case EveryTrigger t:
                if (!(t.Ms > 0) || !double.IsFinite(t.Ms))
                {
                    add(Loc.T("every의 ms는 0보다 커야 합니다."));
                }
                else if (SimDuration.FromMilliseconds(t.Ms).Nanoseconds <= 0)
                {
                    // Rounds to no time at all, so the rule would repeat forever without the clock moving.
                    add(Loc.T("every의 ms가 너무 작습니다. 0.000001(1ns) 이상이어야 합니다."));
                }

                break;
        }
    }

    private static void CheckAction(RuleAction action, DeviceHost host, Action<string> add)
    {
        switch (action)
        {
            case DelayAction a when a.Ms < 0 || !double.IsFinite(a.Ms):
                add(Loc.T("delay의 ms는 0 이상이어야 합니다."));
                break;
            case SetTagAction a:
                CheckTag(host, a.Device, a.Tag, a.Text is not null, add);
                break;
            case AddTagAction a:
                CheckTag(host, a.Device, a.Tag, asText: false, add);
                if (a.Modulo is { } modulo && !(modulo > 0))
                {
                    add(Loc.T("modulo는 0보다 커야 합니다."));
                }

                break;
            case CopyTagAction a:
                var toText = IsText(host, a.Device, a.Tag);
                var fromText = IsText(host, a.FromDevice ?? a.Device, a.FromTag);
                CheckTag(host, a.Device, a.Tag, toText ?? false, add);
                CheckTag(host, a.FromDevice ?? a.Device, a.FromTag, fromText ?? false, add);
                if (toText is { } to && fromText is { } from && to != from)
                {
                    add(Loc.F("'{0}'와 '{1}'는 둘 다 숫자이거나 둘 다 문자열이어야 합니다.", a.FromTag, a.Tag));
                }

                break;
            case SetIoAction a:
                CheckIo(host, a.Device, a.Channel, a.Output, add);
                break;
            case SendAction a:
                Capability<IMessageChannel>(host, a.Device, add);
                break;
            case InjectAction a:
                Capability<IMessageChannel>(host, a.Device, add);
                break;
            case TriggerAction a:
                Capability<ICamera>(host, a.Device, add);
                break;
            case HomeAction a:
                CheckAxis(Capability<IMotionController>(host, a.Device, add), a.Axis, add);
                break;
            case MoveAction a:
                var motion = Capability<IMotionController>(host, a.Device, add);
                if (a.Targets.Count + a.TargetsFromTags.Count == 0)
                {
                    add(Loc.T("move에 목표(targets 또는 targetsFromTags)가 없습니다."));
                }

                foreach (var axis in a.Targets.Keys.Concat(a.TargetsFromTags.Keys))
                {
                    CheckAxis(motion, axis, add);
                }

                foreach (var (axis, source) in a.TargetsFromTags)
                {
                    if (a.Targets.ContainsKey(axis))
                    {
                        add(Loc.F("축 '{0}'의 목표가 targets와 targetsFromTags에 모두 있습니다.", axis));
                    }

                    if (SplitTagReference(source) is { } reference)
                    {
                        CheckTag(host, reference.Device, reference.Tag, asText: false, add);
                    }
                    else
                    {
                        add(Loc.F("targetsFromTags의 '{0}'는 \"장비:태그\" 형식이어야 합니다.", source));
                    }
                }

                if (!(a.VelocityMmPerS > 0) || !(a.AccelerationMmPerS2 > 0))
                {
                    add(Loc.T("move의 속도와 가속도는 0보다 커야 합니다."));
                }

                break;
        }
    }

    private static T? Capability<T>(DeviceHost host, string device, Action<string> add)
        where T : class
    {
        var found = host.Devices.FirstOrDefault(d => d.Id == device);
        if (found is null)
        {
            add(Loc.F("디바이스 '{0}'가 프로젝트에 없습니다.", device));
            return null;
        }

        var capability = found.GetCapability<T>();
        if (capability is null)
        {
            add(Loc.F("디바이스 '{0}'는 {1} 기능을 지원하지 않습니다.", device, typeof(T).Name));
        }

        return capability;
    }

    private static bool? IsText(DeviceHost host, string device, string tag)
    {
        var found = host.Devices.FirstOrDefault(d => d.Id == device);
        var plc = found?.GetCapability<IPlcMemory>();
        if (plc is null || !plc.TagNames.Contains(tag))
        {
            return null;
        }

        return found!.GetCapability<IPlcText>()?.IsText(tag) == true;
    }

    private static void CheckTag(DeviceHost host, string device, string tag, bool asText, Action<string> add)
    {
        var plc = Capability<IPlcMemory>(host, device, add);
        if (plc is null)
        {
            return;
        }

        if (!plc.TagNames.Contains(tag))
        {
            add(Loc.F("태그 '{0}'가 {1}에 없습니다.", tag, device));
            return;
        }

        var isText = IsText(host, device, tag) == true;
        if (asText && !isText)
        {
            add(Loc.F("태그 '{0}'는 문자열 태그가 아닙니다.", tag));
        }
        else if (!asText && isText)
        {
            add(Loc.F("태그 '{0}'는 문자열 태그입니다. 문자열 값(text, equalsText, startsWith, contains)을 쓰세요.", tag));
        }
    }

    private static void CheckIo(DeviceHost host, string device, int channel, bool output, Action<string> add)
    {
        var io = Capability<IDigitalIo>(host, device, add);
        if (io is not null && (channel < 0 || channel >= (output ? io.OutputCount : io.InputCount)))
        {
            add(Loc.F("{0}의 채널 {1}이 범위를 벗어났습니다.", device, channel));
        }
    }

    private static void CheckAxis(IMotionController? motion, string axis, Action<string> add)
    {
        if (motion is not null && !motion.Axes.Contains(axis))
        {
            add(Loc.F("축 '{0}'가 없습니다.", axis));
        }
    }

    private static (string Device, string Tag)? SplitTagReference(string reference)
    {
        var colon = reference.IndexOf(':', StringComparison.Ordinal);
        return colon <= 0 || colon == reference.Length - 1 ? null : (reference[..colon], reference[(colon + 1)..]);
    }

    private void WatchTag(RuleDefinition rule, TagTrigger trigger)
    {
        var plc = _host.GetCapability<IPlcMemory>(trigger.Device);
        var active = trigger.Holds(plc.ReadTag(trigger.Tag));
        plc.TagChanged += (tag, _) =>
        {
            if (tag != trigger.Tag)
            {
                return;
            }

            // The current value, not the event's: a rule run by an earlier handler of the same change may already have
            // written the tag again, and the edge must follow what the tag holds now.
            var now = trigger.Holds(plc.ReadTag(trigger.Tag));
            var rising = now && !active;
            active = now;
            if (rising)
            {
                Fire(rule);
            }
        };
    }

    private void WatchText(RuleDefinition rule, TagTrigger trigger)
    {
        var plc = _host.GetCapability<IPlcText>(trigger.Device);
        var active = trigger.Holds(plc.ReadText(trigger.Tag));
        plc.TextChanged += (tag, _) =>
        {
            if (tag != trigger.Tag)
            {
                return;
            }

            var now = trigger.Holds(plc.ReadText(trigger.Tag));
            var rising = now && !active;
            active = now;
            if (rising)
            {
                Fire(rule);
            }
        };
    }

    private void WatchIo(RuleDefinition rule, IoTrigger trigger)
    {
        var io = _host.GetCapability<IDigitalIo>(trigger.Device);
        io.LevelChanged += (isOutput, channel, level) =>
        {
            if (isOutput == trigger.Output && channel == trigger.Channel && level == trigger.Level)
            {
                Fire(rule);
            }
        };
    }

    private void WatchMessages(RuleDefinition rule, MessageTrigger trigger)
    {
        var channel = _host.GetCapability<IMessageChannel>(trigger.Device);
        var test = trigger.Test();
        channel.MessageReceived += message =>
        {
            bool matched;
            try
            {
                matched = test(message);
            }
            catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
            {
                Error(rule, $"정규식 검사가 너무 오래 걸립니다: {trigger.Matches}");
                return;
            }

            if (matched)
            {
                Fire(rule);
            }
        };
    }

    private void Repeat(RuleDefinition rule, SimDuration period) => _engine.Schedule(period, () =>
    {
        Fire(rule);
        Repeat(rule, period);
    });

    private void Fire(RuleDefinition rule)
    {
        if (_stopped.Contains(rule))
        {
            return;
        }

        if (_depth >= MaxChainDepth)
        {
            Error(rule, $"지연 없이 규칙이 서로를 {MaxChainDepth}번 넘게 불러 멈췄습니다. 규칙이 서로를 계속 부르지 않는지 확인하세요.");
            return;
        }

        var now = _engine.Now;
        var count = _fires.TryGetValue(rule, out var last) && last.At == now ? last.Count + 1 : 1;
        _fires[rule] = (now, count);
        if (count > MaxFiresPerInstant)
        {
            _stopped.Add(rule);
            Error(rule, $"같은 시각에 {MaxFiresPerInstant}번 넘게 실행되어 이 규칙을 멈췄습니다. 지연이 0인 동작으로 규칙이 자기 자신이나 서로를 계속 부르지 않는지 확인하세요.");
            return;
        }

        _engine.Publish(TraceSource, "rule.fire", rule.Id);
        if (rule.DelayMs > 0)
        {
            _engine.Schedule(SimDuration.FromMilliseconds(rule.DelayMs), () => Run(rule, 0));
        }
        else
        {
            Run(rule, 0);
        }
    }

    private void Run(RuleDefinition rule, int start)
    {
        _depth++;
        try
        {
            for (var i = start; i < rule.Then.Count; i++)
            {
                var next = i + 1;
                switch (rule.Then[i])
                {
                    case DelayAction a:
                        _engine.Schedule(SimDuration.FromMilliseconds(a.Ms), () => Run(rule, next));
                        return;
                    case HomeAction a:
                        Follow(rule, next, $"{a.Device} {a.Axis}", _host.GetCapability<IMotionController>(a.Device).Home(a.Axis));
                        return;
                    case MoveAction a:
                        Follow(rule, next, $"{a.Device} {string.Join(",", a.Targets.Keys.Concat(a.TargetsFromTags.Keys))}", Move(a));
                        return;
                    case TriggerAction a:
                        Capture(rule, next, a.Device);
                        return;
                    default:
                        Do(rule.Then[i]);
                        break;
                }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or KeyNotFoundException or InvalidOperationException)
        {
            Error(rule, ex.Message);
        }
        finally
        {
            _depth--;
        }
    }

    private void Do(RuleAction action)
    {
        switch (action)
        {
            case SetTagAction { Text: { } text } a:
                _host.GetCapability<IPlcText>(a.Device).WriteText(a.Tag, text);
                break;
            case SetTagAction a:
                _host.GetCapability<IPlcMemory>(a.Device).WriteTag(a.Tag, a.Value);
                break;
            case AddTagAction a:
                var plc = _host.GetCapability<IPlcMemory>(a.Device);
                var sum = plc.ReadTag(a.Tag) + a.Value;
                if (a.Modulo is { } modulo)
                {
                    sum = ((sum % modulo) + modulo) % modulo;
                }

                plc.WriteTag(a.Tag, sum);
                break;
            case CopyTagAction a:
                var from = a.FromDevice ?? a.Device;
                if (_host.GetCapability<IPlcMemory>(a.Device) is IPlcText target && target.IsText(a.Tag))
                {
                    target.WriteText(a.Tag, _host.GetCapability<IPlcText>(from).ReadText(a.FromTag));
                }
                else
                {
                    _host.GetCapability<IPlcMemory>(a.Device).WriteTag(a.Tag, _host.GetCapability<IPlcMemory>(from).ReadTag(a.FromTag));
                }

                break;
            case SetIoAction a:
                var io = _host.GetCapability<IDigitalIo>(a.Device);
                if (a.Output)
                {
                    io.SetOutput(a.Channel, a.Level);
                }
                else
                {
                    io.SetInput(a.Channel, a.Level);
                }

                break;
            case SendAction a:
                _host.GetCapability<IMessageChannel>(a.Device).Send(a.Payload);
                break;
            case InjectAction a:
                _host.GetCapability<IMessageChannel>(a.Device).InjectInbound(a.Payload);
                break;
        }
    }

    private MotionOperation Move(MoveAction a)
    {
        var targets = new Dictionary<string, double>(a.Targets, StringComparer.Ordinal);
        foreach (var (axis, source) in a.TargetsFromTags)
        {
            var (device, tag) = SplitTagReference(source)!.Value;
            targets[axis] = _host.GetCapability<IPlcMemory>(device).ReadTag(tag);
        }

        return _host.GetCapability<IMotionController>(a.Device).MoveLinear(targets, new MotionProfile(a.VelocityMmPerS, a.AccelerationMmPerS2));
    }

    private void Follow(RuleDefinition rule, int next, string what, MotionOperation operation) => operation.OnFinished(finished =>
    {
        if (finished.Outcome == MotionOutcome.Completed)
        {
            Run(rule, next);
        }
        else
        {
            Error(rule, $"{what}: {finished.Outcome} {finished.Message}".TrimEnd());
        }
    });

    private void Capture(RuleDefinition rule, int next, string device)
    {
        var camera = _host.GetCapability<ICamera>(device);
        void OnFrame(CameraFrame frame)
        {
            camera.FrameReady -= OnFrame;
            Run(rule, next);
        }

        camera.FrameReady += OnFrame;
        if (!camera.Trigger())
        {
            camera.FrameReady -= OnFrame;
            Error(rule, $"{device}: 촬상을 시작하지 못했습니다.");
        }
    }

    // Recorded in the trace, so Korean here like the scenario runner's failures, and translated where shown.
    private void Error(RuleDefinition rule, string problem) =>
        _engine.Publish(TraceSource, "rule.error", $"규칙 '{rule.Id}': {problem}", SimEventSeverity.Warning);
}
