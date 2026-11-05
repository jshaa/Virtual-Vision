using System.Globalization;

namespace VirtualVision.Abstractions;

/// <summary>A span of simulation time, stored as whole nanoseconds so it accumulates no rounding error.</summary>
/// <param name="Nanoseconds">Length of the span in nanoseconds.</param>
public readonly record struct SimDuration(long Nanoseconds) : IComparable<SimDuration>
{
    /// <summary>A zero-length span.</summary>
    public static readonly SimDuration Zero = new(0);

    /// <summary>Creates a span from milliseconds, rounded to the nearest nanosecond.</summary>
    /// <param name="milliseconds">Length in milliseconds.</param>
    /// <returns>The equivalent span.</returns>
    public static SimDuration FromMilliseconds(double milliseconds) => new((long)Math.Round(milliseconds * 1_000_000.0));

    /// <summary>Creates a span from seconds, rounded to the nearest nanosecond.</summary>
    /// <param name="seconds">Length in seconds.</param>
    /// <returns>The equivalent span.</returns>
    public static SimDuration FromSeconds(double seconds) => new((long)Math.Round(seconds * 1_000_000_000.0));

    /// <summary>Length in milliseconds.</summary>
    public double TotalMilliseconds => Nanoseconds / 1_000_000.0;

    /// <summary>Length in seconds.</summary>
    public double TotalSeconds => Nanoseconds / 1_000_000_000.0;

    /// <inheritdoc />
    public int CompareTo(SimDuration other) => Nanoseconds.CompareTo(other.Nanoseconds);

    /// <summary>Adds two spans.</summary>
    /// <param name="a">First span.</param>
    /// <param name="b">Second span.</param>
    /// <returns>The sum.</returns>
    public static SimDuration operator +(SimDuration a, SimDuration b) => new(a.Nanoseconds + b.Nanoseconds);

    /// <summary>Compares two spans.</summary>
    /// <param name="a">First span.</param>
    /// <param name="b">Second span.</param>
    /// <returns>True when <paramref name="a"/> is longer.</returns>
    public static bool operator >(SimDuration a, SimDuration b) => a.Nanoseconds > b.Nanoseconds;

    /// <summary>Compares two spans.</summary>
    /// <param name="a">First span.</param>
    /// <param name="b">Second span.</param>
    /// <returns>True when <paramref name="a"/> is shorter.</returns>
    public static bool operator <(SimDuration a, SimDuration b) => a.Nanoseconds < b.Nanoseconds;

    /// <inheritdoc />
    public override string ToString() => TotalMilliseconds.ToString("0.###", CultureInfo.InvariantCulture) + " ms";
}

/// <summary>A point on the simulation clock, in whole nanoseconds since the simulation started.</summary>
/// <param name="Nanoseconds">Nanoseconds since simulation start.</param>
public readonly record struct SimTime(long Nanoseconds) : IComparable<SimTime>
{
    /// <summary>The start of the simulation.</summary>
    public static readonly SimTime Zero = new(0);

    /// <inheritdoc />
    public int CompareTo(SimTime other) => Nanoseconds.CompareTo(other.Nanoseconds);

    /// <summary>Moves a time forward.</summary>
    /// <param name="t">Starting time.</param>
    /// <param name="d">Span to add.</param>
    /// <returns>The later time.</returns>
    public static SimTime operator +(SimTime t, SimDuration d) => new(t.Nanoseconds + d.Nanoseconds);

    /// <summary>Measures the span between two times.</summary>
    /// <param name="a">Later time.</param>
    /// <param name="b">Earlier time.</param>
    /// <returns>The elapsed span.</returns>
    public static SimDuration operator -(SimTime a, SimTime b) => new(a.Nanoseconds - b.Nanoseconds);

    /// <summary>Compares two times.</summary>
    /// <param name="a">First time.</param>
    /// <param name="b">Second time.</param>
    /// <returns>True when <paramref name="a"/> is later.</returns>
    public static bool operator >(SimTime a, SimTime b) => a.Nanoseconds > b.Nanoseconds;

    /// <summary>Compares two times.</summary>
    /// <param name="a">First time.</param>
    /// <param name="b">Second time.</param>
    /// <returns>True when <paramref name="a"/> is earlier.</returns>
    public static bool operator <(SimTime a, SimTime b) => a.Nanoseconds < b.Nanoseconds;

    /// <summary>Compares two times.</summary>
    /// <param name="a">First time.</param>
    /// <param name="b">Second time.</param>
    /// <returns>True when <paramref name="a"/> is not earlier.</returns>
    public static bool operator >=(SimTime a, SimTime b) => a.Nanoseconds >= b.Nanoseconds;

    /// <summary>Compares two times.</summary>
    /// <param name="a">First time.</param>
    /// <param name="b">Second time.</param>
    /// <returns>True when <paramref name="a"/> is not later.</returns>
    public static bool operator <=(SimTime a, SimTime b) => a.Nanoseconds <= b.Nanoseconds;

    /// <inheritdoc />
    public override string ToString()
    {
        var totalMs = Nanoseconds / 1_000_000;
        return string.Format(
            CultureInfo.InvariantCulture,
            "{0:00}:{1:00}:{2:00}.{3:000}",
            totalMs / 3_600_000,
            totalMs / 60_000 % 60,
            totalMs / 1000 % 60,
            totalMs % 1000);
    }
}
