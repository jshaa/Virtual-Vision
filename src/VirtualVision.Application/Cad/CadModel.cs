using System.Globalization;
using VirtualVision.Abstractions;

namespace VirtualVision.Application.Cad;

/// <summary>A triangle mesh in the units of its source file.</summary>
public sealed class CadMesh
{
    /// <summary>Creates a mesh and measures it.</summary>
    /// <param name="positions">Nine values per triangle: three corners, each X, Y, Z.</param>
    public CadMesh(float[] positions)
    {
        ArgumentNullException.ThrowIfNull(positions);
        if (positions.Length % 9 != 0)
        {
            throw new ArgumentException("A mesh needs nine values per triangle.", nameof(positions));
        }

        Positions = positions;
        if (positions.Length == 0)
        {
            return;
        }

        var low = new[] { double.MaxValue, double.MaxValue, double.MaxValue };
        var high = new[] { double.MinValue, double.MinValue, double.MinValue };
        for (var i = 0; i < positions.Length; i++)
        {
            var axis = i % 3;
            var value = positions[i];
            if (value < low[axis])
            {
                low[axis] = value;
            }

            if (value > high[axis])
            {
                high[axis] = value;
            }
        }

        Bounds = new CadBounds(low[0], low[1], low[2], high[0], high[1], high[2]);
    }

    /// <summary>Nine values per triangle: three corners, each X, Y, Z.</summary>
    public float[] Positions { get; }

    /// <summary>The number of triangles.</summary>
    public int TriangleCount => Positions.Length / 9;

    /// <summary>The extents, in the source file's units.</summary>
    public CadBounds Bounds { get; }
}

/// <summary>An axis-aligned box.</summary>
/// <param name="MinX">Lowest X.</param>
/// <param name="MinY">Lowest Y.</param>
/// <param name="MinZ">Lowest Z.</param>
/// <param name="MaxX">Highest X.</param>
/// <param name="MaxY">Highest Y.</param>
/// <param name="MaxZ">Highest Z.</param>
public readonly record struct CadBounds(double MinX, double MinY, double MinZ, double MaxX, double MaxY, double MaxZ)
{
    /// <summary>Size along X.</summary>
    public double SizeX => MaxX - MinX;

    /// <summary>Size along Y.</summary>
    public double SizeY => MaxY - MinY;

    /// <summary>Size along Z.</summary>
    public double SizeZ => MaxZ - MinZ;

    /// <summary>The longest of the three sizes.</summary>
    public double LongestSide => Math.Max(SizeX, Math.Max(SizeY, SizeZ));
}

/// <summary>Which way a model's "up" points in its file. CAD systems disagree: SolidWorks defaults to Y, many others to Z.</summary>
public enum UpAxis
{
    /// <summary>+Z is up. Matches this application's floor plan.</summary>
    PlusZ,

    /// <summary>+Y is up. The SolidWorks default.</summary>
    PlusY,

    /// <summary>+X is up.</summary>
    PlusX,

    /// <summary>-Z is up.</summary>
    MinusZ,

    /// <summary>-Y is up.</summary>
    MinusY,

    /// <summary>-X is up.</summary>
    MinusX,
}

/// <summary>
/// Converts file coordinates to plant coordinates: X and Y on the floor, Z up, millimeters, origin at the center of the
/// model's base. Up-axis changes are proper rotations, so models are never mirrored and triangles keep their facing.
/// </summary>
public static class CadTransform
{
    /// <summary>Rotates a point so that the given axis points up.</summary>
    /// <param name="up">Which file axis is up.</param>
    /// <param name="x">File X.</param>
    /// <param name="y">File Y.</param>
    /// <param name="z">File Z.</param>
    /// <returns>The rotated point.</returns>
    public static (double X, double Y, double Z) Rotate(UpAxis up, double x, double y, double z) => up switch
    {
        UpAxis.PlusY => (x, -z, y),
        UpAxis.PlusX => (y, z, x),
        UpAxis.MinusZ => (x, -y, -z),
        UpAxis.MinusY => (x, z, -y),
        UpAxis.MinusX => (-y, z, -x),
        _ => (x, y, z),
    };

    /// <summary>Computes a model's real size once placed.</summary>
    /// <param name="bounds">Its extents in file units.</param>
    /// <param name="millimetersPerUnit">The size of one file unit.</param>
    /// <param name="up">Which file axis is up.</param>
    /// <returns>Width (plant X), depth (plant Y) and height (plant Z) in millimeters.</returns>
    public static Dimensions3D RealSize(CadBounds bounds, double millimetersPerUnit, UpAxis up)
    {
        var (w, d, h) = Rotate(up, bounds.SizeX, bounds.SizeY, bounds.SizeZ);
        return new Dimensions3D(Math.Abs(w) * millimetersPerUnit, Math.Abs(d) * millimetersPerUnit, Math.Abs(h) * millimetersPerUnit);
    }

    /// <summary>Converts a mesh to plant coordinates, ready to place at a device's pose.</summary>
    /// <param name="mesh">The mesh in file units.</param>
    /// <param name="millimetersPerUnit">The size of one file unit.</param>
    /// <param name="up">Which file axis is up.</param>
    /// <returns>Nine values per triangle, in millimeters, with the origin at the center of the base.</returns>
    public static double[] ToPlant(CadMesh mesh, double millimetersPerUnit, UpAxis up)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        var source = mesh.Positions;
        var result = new double[source.Length];
        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        for (var i = 0; i < source.Length; i += 3)
        {
            var (x, y, z) = Rotate(up, source[i], source[i + 1], source[i + 2]);
            x *= millimetersPerUnit;
            y *= millimetersPerUnit;
            z *= millimetersPerUnit;
            result[i] = x;
            result[i + 1] = y;
            result[i + 2] = z;
            minX = Math.Min(minX, x);
            minY = Math.Min(minY, y);
            minZ = Math.Min(minZ, z);
            maxX = Math.Max(maxX, x);
            maxY = Math.Max(maxY, y);
        }

        var centerX = (minX + maxX) / 2;
        var centerY = (minY + maxY) / 2;
        for (var i = 0; i < result.Length; i += 3)
        {
            result[i] -= centerX;
            result[i + 1] -= centerY;
            result[i + 2] -= minZ;
        }

        return result;
    }
}

/// <summary>Length units offered when a file does not say which it uses.</summary>
public static class LengthUnits
{
    /// <summary>The offered units, smallest first.</summary>
    public static IReadOnlyList<(string Name, double MillimetersPerUnit)> All { get; } =
    [
        ("mm", 1),
        ("cm", 10),
        ("inch", 25.4),
        ("ft", 304.8),
        ("m", 1000),
    ];

    /// <summary>Formats a length in millimeters, centimeters and meters, so an equivalence like 1000 mm = 100 cm = 1 m is visible at a glance.</summary>
    /// <param name="size">The size.</param>
    /// <returns>The text.</returns>
    public static string DescribeSize(Dimensions3D size)
    {
        var ci = CultureInfo.InvariantCulture;
        return string.Create(ci, $"{size.WidthMm:0.#} × {size.DepthMm:0.#} × {size.HeightMm:0.#} mm") + "\n"
            + string.Create(ci, $"{size.WidthMm / 10:0.##} × {size.DepthMm / 10:0.##} × {size.HeightMm / 10:0.##} cm") + "\n"
            + string.Create(ci, $"{size.WidthMm / 1000:0.###} × {size.DepthMm / 1000:0.###} × {size.HeightMm / 1000:0.###} m");
    }
}
