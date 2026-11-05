namespace VirtualVision.Drivers;

/// <summary>A distance-over-time curve whose position can be evaluated in closed form at any moment.</summary>
public interface IMotionSegment
{
    /// <summary>Total duration.</summary>
    double DurationSeconds { get; }

    /// <summary>The deceleration to use when this motion is stopped early.</summary>
    double Deceleration { get; }

    /// <summary>Evaluates the curve.</summary>
    /// <param name="t">Time since the segment began.</param>
    /// <returns>Distance covered and current speed.</returns>
    (double Distance, double Speed) Sample(double t);
}

/// <summary>
/// A trapezoidal velocity profile, or a triangular one when the distance is too short to reach full speed. Evaluated
/// analytically instead of integrated in steps, so positions carry no accumulated error and any time can be queried.
/// </summary>
public sealed class TrapezoidProfile : IMotionSegment
{
    private readonly double _acceleration;
    private readonly double _deceleration;
    private readonly double _peak;
    private readonly double _accelTime;
    private readonly double _cruiseTime;
    private readonly double _decelTime;
    private readonly double _distance;

    /// <summary>Plans a move.</summary>
    /// <param name="distance">Distance to cover. Must not be negative.</param>
    /// <param name="velocity">Speed limit. Must be positive.</param>
    /// <param name="acceleration">Acceleration. Must be positive.</param>
    /// <param name="deceleration">Deceleration. Must be positive.</param>
    public TrapezoidProfile(double distance, double velocity, double acceleration, double deceleration)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(distance);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(velocity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(acceleration);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(deceleration);

        _distance = distance;
        _acceleration = acceleration;
        _deceleration = deceleration;

        // The speed reached if accelerating then braking with no cruise phase.
        var triangularPeak = Math.Sqrt(2.0 * distance * acceleration * deceleration / (acceleration + deceleration));
        _peak = Math.Min(velocity, triangularPeak);
        _accelTime = _peak / acceleration;
        _decelTime = _peak / deceleration;
        var rampDistance = (_peak * _accelTime / 2.0) + (_peak * _decelTime / 2.0);
        _cruiseTime = _peak > 0 ? Math.Max(0, distance - rampDistance) / _peak : 0;
        DurationSeconds = _accelTime + _cruiseTime + _decelTime;
    }

    /// <inheritdoc />
    public double DurationSeconds { get; }

    /// <summary>The highest speed the move reaches.</summary>
    public double PeakSpeed => _peak;

    /// <inheritdoc />
    public double Deceleration => _deceleration;

    /// <inheritdoc />
    public (double Distance, double Speed) Sample(double t)
    {
        if (t <= 0)
        {
            return (0, 0);
        }

        if (t >= DurationSeconds)
        {
            return (_distance, 0);
        }

        if (t < _accelTime)
        {
            return (_acceleration * t * t / 2.0, _acceleration * t);
        }

        var afterAccel = _peak * _accelTime / 2.0;
        if (t < _accelTime + _cruiseTime)
        {
            return (afterAccel + (_peak * (t - _accelTime)), _peak);
        }

        var inDecel = t - _accelTime - _cruiseTime;
        return (afterAccel + (_peak * _cruiseTime) + (_peak * inDecel) - (_deceleration * inDecel * inDecel / 2.0), _peak - (_deceleration * inDecel));
    }
}

/// <summary>Braking from a given speed to a stop.</summary>
public sealed class BrakingSegment : IMotionSegment
{
    private readonly double _speed;
    private readonly double _deceleration;

    /// <summary>Plans the braking.</summary>
    /// <param name="speed">Speed when braking begins.</param>
    /// <param name="deceleration">Deceleration. Must be positive.</param>
    public BrakingSegment(double speed, double deceleration)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(deceleration);
        _speed = Math.Abs(speed);
        _deceleration = deceleration;
        DurationSeconds = _speed / deceleration;
    }

    /// <inheritdoc />
    public double DurationSeconds { get; }

    /// <inheritdoc />
    public double Deceleration => _deceleration;

    /// <inheritdoc />
    public (double Distance, double Speed) Sample(double t)
    {
        var clamped = Math.Clamp(t, 0, DurationSeconds);
        return ((_speed * clamped) - (_deceleration * clamped * clamped / 2.0), _speed - (_deceleration * clamped));
    }
}
