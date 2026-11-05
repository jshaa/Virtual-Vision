using VirtualVision.Abstractions;
using VirtualVision.Drivers;
using VirtualVision.Engine;
using Xunit;

namespace VirtualVision.Drivers.Tests;

public sealed class MotionTests
{
    private static (SimulationEngine Engine, DeviceHost Host, VirtualMotionController Motion) Create(double settleMs = 0)
    {
        var engine = new SimulationEngine();
        var host = new DeviceHost(engine);
        var motion = new VirtualMotionController("m", new MotionOptions
        {
            SettleMs = settleMs,
            Axes =
            [
                new AxisOptions { Name = "X", MinMm = -500, MaxMm = 500, HomeMm = 0, InitialMm = 100, HomeVelocityMmPerS = 100, HomeAccelerationMmPerS2 = 1000 },
                new AxisOptions { Name = "Y", MinMm = -500, MaxMm = 500 },
            ],
        });
        host.Add(motion);
        host.StartDevices();
        return (engine, host, motion);
    }

    [Fact]
    public void Trapezoid_ReachesFullSpeed_ForLongMoves()
    {
        // 1000 mm at 100 mm/s with 100 mm/s²: 1 s ramp up (50 mm), 9 s cruise (900 mm), 1 s ramp down (50 mm).
        var profile = new TrapezoidProfile(1000, 100, 100, 100);

        Assert.Equal(11.0, profile.DurationSeconds, 9);
        Assert.Equal(100.0, profile.PeakSpeed, 9);
        Assert.Equal(50.0, profile.Sample(1).Distance, 9);
        Assert.Equal(100.0, profile.Sample(5).Speed, 9);
        Assert.Equal(450.0, profile.Sample(5).Distance, 9);
        Assert.Equal(1000.0, profile.Sample(11).Distance, 9);
        Assert.Equal(0.0, profile.Sample(11).Speed, 9);
    }

    [Fact]
    public void Trapezoid_BecomesTriangular_WhenTooShortForFullSpeed()
    {
        // 100 mm with 100 mm/s²: peak = sqrt(100 * 100) = 100 mm/s at the midpoint, 2 s in total.
        var profile = new TrapezoidProfile(100, 1000, 100, 100);

        Assert.Equal(100.0, profile.PeakSpeed, 9);
        Assert.Equal(2.0, profile.DurationSeconds, 9);
        Assert.Equal(50.0, profile.Sample(1).Distance, 9);
    }

    [Fact]
    public void Trapezoid_AsymmetricAcceleration_CoversExactDistance()
    {
        var profile = new TrapezoidProfile(333, 90, 500, 123);

        Assert.Equal(333.0, profile.Sample(profile.DurationSeconds - 1e-12).Distance, 6);
    }

    [Theory]
    [InlineData(0, 100, 100, 100)]
    public void Trapezoid_ZeroDistance_TakesNoTime(double distance, double v, double a, double d)
    {
        Assert.Equal(0.0, new TrapezoidProfile(distance, v, a, d).DurationSeconds);
    }

    [Fact]
    public void MoveAbsolute_CompletesAtExactPlannedTime_AtTarget()
    {
        var (engine, _, motion) = Create();
        using (engine)
        {
            var op = motion.MoveAbsolute("Y", 100, new MotionProfile(100, 100));

            engine.RunUntil();

            Assert.Equal(MotionOutcome.Completed, op.Outcome);
            Assert.Equal(2.0, new SimDuration(engine.Now.Nanoseconds).TotalSeconds, 6);
            Assert.Equal(100.0, motion.GetState("Y").PositionMm, 9);
            Assert.Equal(AxisStatus.Idle, motion.GetState("Y").Status);
        }
    }

    [Fact]
    public void GetState_MidMove_ReturnsAnalyticPositionAndVelocity()
    {
        var (engine, _, motion) = Create();
        using (engine)
        {
            motion.MoveAbsolute("Y", -100, new MotionProfile(100, 100));

            engine.RunUntil(limit: SimTime.Zero + SimDuration.FromSeconds(1));

            var state = motion.GetState("Y");
            Assert.Equal(-50.0, state.PositionMm, 6);
            Assert.Equal(-100.0, state.VelocityMmPerS, 6);
            Assert.Equal(AxisStatus.Moving, state.Status);
        }
    }

    [Fact]
    public void SettleTime_DelaysCompletion()
    {
        var (engine, _, motion) = Create(settleMs: 250);
        using (engine)
        {
            motion.MoveAbsolute("Y", 100, new MotionProfile(100, 100));

            engine.RunUntil();

            Assert.Equal(2.25, new SimDuration(engine.Now.Nanoseconds).TotalSeconds, 6);
        }
    }

    [Fact]
    public void MoveLinear_AxesArriveTogether_AndStayOnTheLine()
    {
        var (engine, _, motion) = Create();
        using (engine)
        {
            // X starts at 100, Y at 0. A 3-4-5 path: dX = 300, dY = 400, length = 500.
            var op = motion.MoveLinear(new Dictionary<string, double> { ["X"] = 400, ["Y"] = 400 }, new MotionProfile(100, 100));
            engine.RunUntil(limit: SimTime.Zero + SimDuration.FromSeconds(3));

            var x = motion.GetState("X");
            var y = motion.GetState("Y");
            Assert.Equal((x.PositionMm - 100) / 300.0, y.PositionMm / 400.0, 6);
            Assert.Equal(0.6, x.VelocityMmPerS / 100.0, 6);
            Assert.Equal(0.8, y.VelocityMmPerS / 100.0, 6);

            engine.RunUntil();
            Assert.Equal(MotionOutcome.Completed, op.Outcome);
            Assert.Equal(400.0, motion.GetState("X").PositionMm, 6);
            Assert.Equal(400.0, motion.GetState("Y").PositionMm, 6);
            Assert.Equal(6.0, new SimDuration(engine.Now.Nanoseconds).TotalSeconds, 6);
        }
    }

    [Fact]
    public void Move_OutsideSoftLimit_IsRejected_WithoutMoving()
    {
        var (engine, _, motion) = Create();
        using (engine)
        {
            var op = motion.MoveAbsolute("Y", 501, new MotionProfile(100, 100));

            Assert.Equal(MotionOutcome.Rejected, op.Outcome);
            Assert.Contains("리밋", op.Message);
            Assert.Equal(0.0, motion.GetState("Y").PositionMm);
        }
    }

    [Fact]
    public void Move_WhileBusy_IsRejected()
    {
        var (engine, _, motion) = Create();
        using (engine)
        {
            var first = motion.MoveAbsolute("Y", 100, new MotionProfile(100, 100));
            var second = motion.MoveAbsolute("Y", 200, new MotionProfile(100, 100));

            Assert.Equal(MotionOutcome.Rejected, second.Outcome);
            engine.RunUntil();
            Assert.Equal(MotionOutcome.Completed, first.Outcome);
        }
    }

    [Fact]
    public void Move_InvalidProfile_IsRejected()
    {
        var (engine, _, motion) = Create();
        using (engine)
        {
            Assert.Equal(MotionOutcome.Rejected, motion.MoveAbsolute("Y", 10, new MotionProfile(0, 100)).Outcome);
            Assert.Equal(MotionOutcome.Rejected, motion.MoveAbsolute("Y", 10, new MotionProfile(100, -1)).Outcome);
        }
    }

    [Fact]
    public void Move_UnknownAxis_Throws()
    {
        var (engine, _, motion) = Create();
        using (engine)
        {
            Assert.Throws<KeyNotFoundException>(() => motion.MoveAbsolute("Z", 10, new MotionProfile(100, 100)));
        }
    }

    [Fact]
    public void Home_MovesToHome_AndSetsHomedFlag()
    {
        var (engine, _, motion) = Create();
        using (engine)
        {
            Assert.False(motion.GetState("X").IsHomed);

            var op = motion.Home("X");
            engine.RunUntil();

            Assert.Equal(MotionOutcome.Completed, op.Outcome);
            Assert.True(motion.GetState("X").IsHomed);
            Assert.Equal(0.0, motion.GetState("X").PositionMm, 9);
        }
    }

    [Fact]
    public void StopDecelerate_BrakesSmoothly_AndReportsStopped()
    {
        var (engine, _, motion) = Create();
        using (engine)
        {
            var op = motion.MoveAbsolute("Y", 500, new MotionProfile(100, 100));
            engine.RunUntil(limit: SimTime.Zero + SimDuration.FromSeconds(2));
            var before = motion.GetState("Y").PositionMm;

            motion.Stop("Y", StopMode.Decelerate);
            engine.RunUntil();

            // 100 mm/s braking at 100 mm/s² covers 50 mm in 1 s.
            Assert.Equal(MotionOutcome.Stopped, op.Outcome);
            Assert.Equal(before + 50, motion.GetState("Y").PositionMm, 6);
            Assert.Equal(3.0, new SimDuration(engine.Now.Nanoseconds).TotalSeconds, 6);
            Assert.Equal(AxisStatus.Idle, motion.GetState("Y").Status);
        }
    }

    [Fact]
    public void StopImmediate_HoldsPositionAtOnce()
    {
        var (engine, _, motion) = Create();
        using (engine)
        {
            var op = motion.MoveAbsolute("Y", 500, new MotionProfile(100, 100));
            engine.RunUntil(limit: SimTime.Zero + SimDuration.FromSeconds(1));

            motion.Stop("Y", StopMode.Immediate);
            engine.RunUntil();

            Assert.Equal(MotionOutcome.Stopped, op.Outcome);
            Assert.Equal(50.0, motion.GetState("Y").PositionMm, 6);
        }
    }

    [Fact]
    public void Fault_ServoAlarm_StrikesMidMove_AndBlocksUntilReset()
    {
        var (engine, host, motion) = Create();
        using (engine)
        {
            host.Faults("m").Arm(new FaultSpec("servo-alarm", Count: 1, Magnitude: 0.5));
            var op = motion.MoveAbsolute("Y", 100, new MotionProfile(100, 100));

            engine.RunUntil();

            Assert.Equal(MotionOutcome.Alarmed, op.Outcome);
            Assert.Equal(1.0, new SimDuration(engine.Now.Nanoseconds).TotalSeconds, 6);
            Assert.Equal(AxisStatus.Alarm, motion.GetState("Y").Status);
            Assert.Equal("SERVO", motion.GetState("Y").AlarmCode);
            Assert.Equal(DeviceHealth.Alarm, motion.Health);
            Assert.Equal(MotionOutcome.Rejected, motion.MoveAbsolute("Y", 0, new MotionProfile(100, 100)).Outcome);

            motion.Reset();

            Assert.Equal(DeviceHealth.Running, motion.Health);
            var retry = motion.MoveAbsolute("Y", 0, new MotionProfile(100, 100));
            engine.RunUntil();
            Assert.Equal(MotionOutcome.Completed, retry.Outcome);
        }
    }

    [Fact]
    public void Fault_HomeFailure_Alarms()
    {
        var (engine, host, motion) = Create();
        using (engine)
        {
            host.Faults("m").Arm(new FaultSpec("home-failure"));

            var op = motion.Home("X");

            Assert.Equal(MotionOutcome.Alarmed, op.Outcome);
            Assert.Equal("HOME", motion.GetState("X").AlarmCode);
        }
    }

    [Fact]
    public void ManualCommands_DriveTheController_AndReportRejection()
    {
        var (engine, _, motion) = Create();
        using (engine)
        {
            var started = motion.Execute("move-abs", new Dictionary<string, string> { ["axis"] = "Y", ["position"] = "50", ["velocity"] = "100", ["acceleration"] = "500" });
            engine.RunUntil();
            var rejected = motion.Execute("move-abs", new Dictionary<string, string> { ["axis"] = "Y", ["position"] = "9999", ["velocity"] = "100", ["acceleration"] = "500" });

            Assert.Equal("시작됨", started);
            Assert.StartsWith("거부", rejected);
            Assert.Equal(50.0, motion.GetState("Y").PositionMm, 6);
        }
    }
}
