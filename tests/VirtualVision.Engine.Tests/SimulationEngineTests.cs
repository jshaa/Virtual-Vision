using VirtualVision.Abstractions;
using VirtualVision.Engine;
using Xunit;

namespace VirtualVision.Engine.Tests;

public sealed class SimulationEngineTests
{
    private sealed class TestDevice(string id) : VirtualDeviceBase(id)
    {
        public IDeviceContext Ctx => Context;

        public Exception? LastFault { get; private set; }

        public override DeviceSnapshot CaptureSnapshot() => new(Id, Health, []);

        public override void OnModelFault(Exception exception)
        {
            LastFault = exception;
            base.OnModelFault(exception);
        }
    }

    [Fact]
    public void Callbacks_RunInTimeThenInsertionOrder()
    {
        using var engine = new SimulationEngine();
        var order = new List<string>();
        engine.Schedule(SimDuration.FromMilliseconds(5), () => order.Add("b1"));
        engine.Schedule(SimDuration.FromMilliseconds(1), () => order.Add("a"));
        engine.Schedule(SimDuration.FromMilliseconds(5), () => order.Add("b2"));

        engine.RunUntil();

        Assert.Equal(["a", "b1", "b2"], order);
        Assert.Equal(SimDuration.FromMilliseconds(5).Nanoseconds, engine.Now.Nanoseconds);
    }

    [Fact]
    public void VirtualTime_DoesNotWaitForTheWallClock()
    {
        using var engine = new SimulationEngine();
        var fired = false;
        engine.Schedule(SimDuration.FromSeconds(3600), () => fired = true);
        var started = DateTime.UtcNow;

        engine.RunUntil();

        Assert.True(fired);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5));
        Assert.Equal(3600.0, new SimDuration(engine.Now.Nanoseconds).TotalSeconds);
    }

    [Fact]
    public void Cancel_PreventsCallback()
    {
        using var engine = new SimulationEngine();
        var fired = false;
        var handle = engine.Schedule(SimDuration.FromMilliseconds(1), () => fired = true);
        engine.Cancel(handle);

        engine.RunUntil();

        Assert.False(fired);
    }

    [Fact]
    public void RunUntil_StopsAtLimit_WithoutRunningLaterWork()
    {
        using var engine = new SimulationEngine();
        var fired = false;
        engine.Schedule(SimDuration.FromSeconds(2), () => fired = true);

        engine.RunUntil(limit: SimTime.Zero + SimDuration.FromSeconds(1));

        Assert.False(fired);
        Assert.Equal(1.0, new SimDuration(engine.Now.Nanoseconds).TotalSeconds);
    }

    private static (string Hash, long Events, string Draws) RunWorkload(ulong seed)
    {
        using var engine = new SimulationEngine(seed);
        var host = new DeviceHost(engine);
        var draws = new List<double>();
        foreach (var id in new[] { "a", "b" })
        {
            var device = new TestDevice(id);
            host.Add(device);
            void Tick()
            {
                var r = device.Ctx.Random.NextDouble();
                draws.Add(r);
                device.Ctx.Events.Publish("tick", r.ToString("R"));
                if (draws.Count < 500)
                {
                    device.Ctx.Scheduler.After(SimDuration.FromMilliseconds(r * 10), Tick);
                }
            }

            device.Ctx.Scheduler.After(SimDuration.Zero, Tick);
        }

        engine.RunUntil();
        return (engine.GetTraceHash(), engine.TraceEventCount, string.Join(",", draws));
    }

    [Fact]
    public void SameSeed_ProducesIdenticalTraceHash()
    {
        var first = RunWorkload(42);
        var second = RunWorkload(42);

        Assert.True(first.Events >= 500);
        Assert.Equal(first.Hash, second.Hash);
        Assert.Equal(first.Draws, second.Draws);
    }

    [Fact]
    public void DifferentSeed_ProducesDifferentTraceHash()
    {
        Assert.NotEqual(RunWorkload(42).Hash, RunWorkload(43).Hash);
    }

    [Fact]
    public void Random_OutputIsPinned_AcrossRuntimeVersions()
    {
        // Published reference values of SplitMix64 for seed 0. A change here would invalidate stored traces.
        var random = new DeterministicRandom(0);

        Assert.Equal(0xE220A8397B1DCDAFUL, random.NextUInt64());
        Assert.Equal(0x6E789E6AA1B965F4UL, random.NextUInt64());
    }

    [Fact]
    public void ModelException_FaultsOnlyTheOwningDevice()
    {
        using var engine = new SimulationEngine();
        var host = new DeviceHost(engine);
        var bad = new TestDevice("bad");
        var good = new TestDevice("good");
        host.Add(bad);
        host.Add(good);
        host.StartDevices();
        var goodRan = false;
        bad.Ctx.Scheduler.After(SimDuration.FromMilliseconds(1), () => throw new InvalidOperationException("boom"));
        good.Ctx.Scheduler.After(SimDuration.FromMilliseconds(2), () => goodRan = true);

        engine.RunUntil();

        Assert.Equal(DeviceHealth.Faulted, bad.Health);
        Assert.IsType<InvalidOperationException>(bad.LastFault);
        Assert.Equal(DeviceHealth.Running, good.Health);
        Assert.True(goodRan);
    }

    [Fact]
    public async Task Gateway_RunsWorkOnEngineThread_AndReturnsResult()
    {
        using var engine = new SimulationEngine();
        engine.Start(ClockMode.AsFastAsPossible);
        var callerThread = Environment.CurrentManagedThreadId;

        var engineThread = await engine.InvokeAsync(() => Environment.CurrentManagedThreadId);

        Assert.NotEqual(callerThread, engineThread);
        await engine.StopAsync();
    }

    [Fact]
    public async Task Gateway_DeferredOperation_CompletesInSimulationTime()
    {
        using var engine = new SimulationEngine();
        engine.Start(ClockMode.AsFastAsPossible);

        var finishedAt = await engine.InvokeDeferredAsync<long>(tcs =>
            engine.Schedule(SimDuration.FromSeconds(100), () => tcs.TrySetResult(engine.Now.Nanoseconds)));

        Assert.Equal(SimDuration.FromSeconds(100).Nanoseconds, finishedAt);
        await engine.StopAsync();
    }

    // Regression: a protocol face passes one token for its whole lifetime. Each call used to leave its cancellation
    // registration on that token, keeping the call and its result alive: memory grew with every Modbus request.
    [Fact]
    public async Task Gateway_CallsWithALongLivedToken_DoNotStayReachable()
    {
        using var engine = new SimulationEngine();
        using var lifetime = new CancellationTokenSource();
        engine.Start(ClockMode.AsFastAsPossible);

        var results = await CallManyTimes(engine, lifetime.Token, 1000);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.True(results.Count(r => r.IsAlive) <= 1, $"{results.Count(r => r.IsAlive)} of {results.Count} results are still reachable.");
        Assert.False(lifetime.IsCancellationRequested);
        await engine.StopAsync();
    }

    [Fact]
    public async Task Gateway_CancellingTheToken_StillCancelsAPendingCall()
    {
        using var engine = new SimulationEngine();
        using var lifetime = new CancellationTokenSource();
        engine.Start(ClockMode.RealTime);

        var pending = engine.InvokeDeferredAsync<int>(_ => { }, lifetime.Token);
        await lifetime.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        await engine.StopAsync();
    }

    // Separate method, so no local of the caller keeps the last result alive.
    private static async Task<List<WeakReference>> CallManyTimes(SimulationEngine engine, CancellationToken token, int count)
    {
        var results = new List<WeakReference>(count);
        for (var i = 0; i < count; i++)
        {
            var value = await engine.InvokeAsync(() => new byte[256], token);
            results.Add(new WeakReference(value));
        }

        return results;
    }

    [Fact]
    public async Task Gateway_RequestsQueuedBeforeStart_RunOnceStarted()
    {
        using var engine = new SimulationEngine();
        var pending = engine.InvokeAsync(() => 1);

        engine.Start(ClockMode.AsFastAsPossible);

        Assert.Equal(1, await pending);
        await engine.StopAsync();
    }

    [Fact]
    public async Task Gateway_RequestsPendingAtDispose_FailInsteadOfHanging()
    {
        var engine = new SimulationEngine();
        var pending = engine.InvokeAsync(() => 1);

        engine.Dispose();

        await Assert.ThrowsAsync<InvalidOperationException>(() => pending);
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.InvokeAsync(() => 2));
    }

    [Fact]
    public async Task RealTime_TracksWallClock()
    {
        using var engine = new SimulationEngine();
        var tcs = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.Schedule(SimDuration.FromMilliseconds(200), () => tcs.TrySetResult(0));
        var started = DateTime.UtcNow;

        engine.Start(ClockMode.RealTime);
        await tcs.Task;
        var elapsed = DateTime.UtcNow - started;
        await engine.StopAsync();

        Assert.InRange(elapsed.TotalMilliseconds, 180, 2000);
        Assert.True(engine.Pacing.Samples > 0);
    }

    [Fact]
    public async Task RealTime_Rate_ScalesTime()
    {
        using var engine = new SimulationEngine();
        var tcs = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.Schedule(SimDuration.FromSeconds(10), () => tcs.TrySetResult(0));
        var started = DateTime.UtcNow;

        engine.Start(ClockMode.RealTime, rate: 100);
        await tcs.Task;
        var elapsed = DateTime.UtcNow - started;
        await engine.StopAsync();

        Assert.InRange(elapsed.TotalMilliseconds, 60, 4000);
    }

    [Fact]
    public async Task Pause_HoldsSimulationTime()
    {
        using var engine = new SimulationEngine();
        engine.Start(ClockMode.RealTime);
        await Task.Delay(30);
        engine.Pause();
        await Task.Delay(30);
        var first = await engine.InvokeAsync(() => engine.Now);
        await Task.Delay(120);
        var second = await engine.InvokeAsync(() => engine.Now);
        engine.Resume();
        await Task.Delay(100);
        var third = await engine.InvokeAsync(() => engine.Now);
        await engine.StopAsync();

        Assert.Equal(first, second);
        Assert.True(third > second);
    }

    [Fact]
    public async Task Lockstep_DoesNotAdvancePastUnacknowledgedTick()
    {
        using var engine = new SimulationEngine();
        var participant = engine.Lockstep.Join("client");
        engine.Start(ClockMode.Lockstep, lockstepQuantum: SimDuration.FromMilliseconds(10));

        var first = await participant.Ticks.ReadAsync();
        await Task.Delay(120);

        // The engine thread is blocked waiting for the acknowledgement, so its clock can be read directly.
        var whileHeld = engine.Now;

        participant.Acknowledge(first.Tick);
        var second = await participant.Ticks.ReadAsync();
        participant.Leave();
        await engine.StopAsync();

        Assert.Equal(SimDuration.FromMilliseconds(10).Nanoseconds, first.Time.Nanoseconds);
        Assert.Equal(first.Time, whileHeld);
        Assert.Equal(SimDuration.FromMilliseconds(20).Nanoseconds, second.Time.Nanoseconds);
    }

    [Fact]
    public async Task Lockstep_CommandSentBeforeAck_TakesEffectBeforeTimeMoves()
    {
        using var engine = new SimulationEngine();
        var participant = engine.Lockstep.Join("client");
        engine.Start(ClockMode.Lockstep, lockstepQuantum: SimDuration.FromMilliseconds(10));

        var tick = await participant.Ticks.ReadAsync();
        var observed = new TaskCompletionSource<SimTime>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.Post(() => observed.TrySetResult(engine.Now));
        participant.Acknowledge(tick.Tick);
        var at = await observed.Task;
        participant.Leave();
        await engine.StopAsync();

        Assert.Equal(tick.Time, at);
    }

    [Fact]
    public void FaultPlan_CountDisarmsAfterFiring()
    {
        using var engine = new SimulationEngine();
        var host = new DeviceHost(engine);
        var device = new TestDevice("d");
        host.Add(device);
        var plan = host.Faults("d");
        plan.Arm(new FaultSpec("x", Count: 2));

        Assert.True(plan.TryFire("x", out _));
        Assert.True(plan.TryFire("x", out _));
        Assert.False(plan.TryFire("x", out _));
        Assert.Empty(plan.Armed);
    }

    [Fact]
    public void FaultPlan_Probability_IsRepeatable()
    {
        static string Pattern()
        {
            using var engine = new SimulationEngine(7);
            var host = new DeviceHost(engine);
            host.Add(new TestDevice("d"));
            var plan = host.Faults("d");
            plan.Arm(new FaultSpec("x", Probability: 0.5));
            return string.Concat(Enumerable.Range(0, 64).Select(i => plan.TryFire("x", out var unused) ? '1' : '0'));
        }

        var pattern = Pattern();

        Assert.Equal(pattern, Pattern());
        Assert.Contains('1', pattern);
        Assert.Contains('0', pattern);
    }

    [Fact]
    public void EventPump_NeverBlocks_AndCountsDrops()
    {
        using var engine = new SimulationEngine();
        using var pump = new EventPump(engine, capacity: 10);

        for (var i = 0; i < 100; i++)
        {
            engine.Publish("t", "k", i.ToString());
        }

        var batch = pump.ReadBatch();

        Assert.Equal(10, batch.Count);
        Assert.Equal("99", batch[^1].Detail);
        Assert.Equal(90, pump.Dropped);
    }
}
