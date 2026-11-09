using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.Application.Cad;

/// <summary>A file that cannot be used as a mesh, with a reason the user can act on.</summary>
public sealed class CadFormatException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What is wrong and what to do about it.</param>
    public CadFormatException(string message)
        : base(message)
    {
    }
}

/// <summary>Reads STL files, both binary and ASCII.</summary>
public static class StlReader
{
    private const int HeaderBytes = 84;
    private const int TriangleBytes = 50;

    /// <summary>Reads a file.</summary>
    /// <param name="path">The file.</param>
    /// <returns>The mesh.</returns>
    /// <exception cref="CadFormatException">The content is not a valid STL.</exception>
    public static CadMesh Read(string path)
    {
        var data = File.ReadAllBytes(path);
        return IsBinary(data) ? ReadBinary(data) : ReadAscii(data);
    }

    /// <summary>Reads the header text of a binary file, which some CAD systems use to identify themselves.</summary>
    /// <param name="path">The file.</param>
    /// <returns>The text, or an empty string for an ASCII file.</returns>
    public static string ReadHeader(string path)
    {
        using var file = File.OpenRead(path);
        var header = new byte[80];
        return file.Read(header, 0, header.Length) == header.Length ? Encoding.Latin1.GetString(header).TrimEnd('\0', ' ') : string.Empty;
    }

    private static bool IsBinary(byte[] data)
    {
        // The size is the only reliable test: many CAD systems also start binary files with the word "solid".
        if (data.Length < HeaderBytes)
        {
            return false;
        }

        var count = BitConverter.ToUInt32(data, 80);
        return HeaderBytes + (count * (long)TriangleBytes) == data.Length;
    }

    private static CadMesh ReadBinary(byte[] data)
    {
        var count = (int)BitConverter.ToUInt32(data, 80);
        var positions = new float[count * 9];
        for (var t = 0; t < count; t++)
        {
            var corners = HeaderBytes + (t * TriangleBytes) + 12;
            Buffer.BlockCopy(data, corners, positions, t * 36, 36);
        }

        return Checked(new CadMesh(positions));
    }

    private static CadMesh ReadAscii(byte[] data)
    {
        var text = Encoding.ASCII.GetString(data);
        if (!text.TrimStart().StartsWith("solid", StringComparison.OrdinalIgnoreCase))
        {
            throw new CadFormatException(Loc.T("STL 파일이 아니거나 손상되었습니다."));
        }

        var values = new List<float>();
        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith("vertex", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var parts = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 4
                || !float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                || !float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
                || !float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var z))
            {
                throw new CadFormatException(Loc.T("STL 파일의 좌표를 읽을 수 없습니다: ") + trimmed);
            }

            values.Add(x);
            values.Add(y);
            values.Add(z);
        }

        if (values.Count % 9 != 0)
        {
            throw new CadFormatException(Loc.T("STL 파일이 중간에 잘렸습니다."));
        }

        return Checked(new CadMesh(values.ToArray()));
    }

    private static CadMesh Checked(CadMesh mesh)
    {
        foreach (var value in mesh.Positions)
        {
            if (!float.IsFinite(value))
            {
                throw new CadFormatException(Loc.T("STL 파일에 잘못된 좌표(NaN 또는 무한대)가 있습니다."));
            }
        }

        return mesh.TriangleCount > 0 ? mesh : throw new CadFormatException(Loc.T("STL 파일에 면이 없습니다."));
    }
}

/// <summary>Reads Wavefront OBJ geometry. Materials and textures are ignored: only shape and size matter here.</summary>
public static class ObjReader
{
    /// <summary>Reads a file.</summary>
    /// <param name="path">The file.</param>
    /// <returns>The mesh.</returns>
    /// <exception cref="CadFormatException">The content is not valid.</exception>
    public static CadMesh Read(string path)
    {
        var vertices = new List<(float X, float Y, float Z)>();
        var positions = new List<float>();
        var lineNumber = 0;
        foreach (var line in File.ReadLines(path))
        {
            lineNumber++;
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                continue;
            }

            try
            {
                if (parts[0] == "v" && parts.Length >= 4)
                {
                    vertices.Add((Float(parts[1]), Float(parts[2]), Float(parts[3])));
                }
                else if (parts[0] == "f" && parts.Length >= 4)
                {
                    AddFace(parts, vertices, positions);
                }
            }
            catch (Exception ex) when (ex is FormatException or ArgumentOutOfRangeException or OverflowException)
            {
                throw new CadFormatException(Loc.F("OBJ 파일 {0}행을 읽을 수 없습니다: {1}", lineNumber, line));
            }
        }

        return positions.Count > 0 ? new CadMesh(positions.ToArray()) : throw new CadFormatException(Loc.T("OBJ 파일에 면이 없습니다."));
    }

    private static float Float(string text) => float.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static void AddFace(string[] parts, List<(float X, float Y, float Z)> vertices, List<float> positions)
    {
        // A face corner reads "v", "v/vt", "v//vn" or "v/vt/vn". Negative indices count back from the latest vertex.
        (float X, float Y, float Z) Corner(string text)
        {
            var slash = text.IndexOf('/', StringComparison.Ordinal);
            var index = int.Parse(slash < 0 ? text : text[..slash], CultureInfo.InvariantCulture);
            return vertices[index > 0 ? index - 1 : vertices.Count + index];
        }

        var first = Corner(parts[1]);
        var previous = Corner(parts[2]);
        for (var i = 3; i < parts.Length; i++)
        {
            var current = Corner(parts[i]);
            foreach (var (x, y, z) in new[] { first, previous, current })
            {
                positions.Add(x);
                positions.Add(y);
                positions.Add(z);
            }

            previous = current;
        }
    }
}

/// <summary>What a STEP file's header says about itself.</summary>
/// <param name="MillimetersPerUnit">The declared length unit, or null if it could not be determined.</param>
/// <param name="UnitName">The declared unit's name.</param>
/// <param name="OriginatingSystem">The CAD system that wrote the file.</param>
public sealed record StepHeader(double? MillimetersPerUnit, string UnitName, string OriginatingSystem)
{
    private const int MaxScanBytes = 64 * 1024 * 1024;

    private static readonly Dictionary<string, double> SiPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".MILLI."] = 1,
        [".CENTI."] = 10,
        [".DECI."] = 100,
        ["$"] = 1000,
        [".KILO."] = 1_000_000,
        [".MICRO."] = 0.001,
    };

    private static readonly Dictionary<string, double> NamedUnits = new(StringComparer.OrdinalIgnoreCase)
    {
        ["INCH"] = 25.4,
        ["FOOT"] = 304.8,
        ["YARD"] = 914.4,
        ["MIL"] = 0.0254,
    };

    /// <summary>Reads the header and unit declaration of a STEP file without parsing the geometry.</summary>
    /// <param name="path">The file.</param>
    /// <returns>What it declares.</returns>
    public static StepHeader Read(string path)
    {
        var text = ReadScanWindow(path);

        // Named fields, not comma counting: a value such as 'CREO PARAMETRIC BY PTC INC, 2017260' contains commas itself.
        var system = Regex.Match(
            text,
            @"FILE_NAME\s*\(\s*'[^']*'\s*,\s*'[^']*'\s*,\s*\([^)]*\)\s*,\s*\([^)]*\)\s*,\s*'[^']*'\s*,\s*'([^']*)'",
            RegexOptions.Singleline).Groups[1].Value;

        // Named units such as inches are defined by a conversion: test for them first, since their definition also names a metre.
        foreach (Match match in Regex.Matches(text, @"CONVERSION_BASED_UNIT\s*\(\s*'([^']*)'"))
        {
            if (NamedUnits.TryGetValue(match.Groups[1].Value, out var named))
            {
                return new StepHeader(named, match.Groups[1].Value.ToLowerInvariant(), system);
            }
        }

        var si = Regex.Match(text, @"LENGTH_UNIT\s*\(\s*\)\s*NAMED_UNIT\s*\(\s*\*\s*\)\s*SI_UNIT\s*\(\s*([^,\s]+)\s*,\s*\.METRE\.\s*\)");
        if (!si.Success)
        {
            si = Regex.Match(text, @"SI_UNIT\s*\(\s*([^,\s]+)\s*,\s*\.METRE\.\s*\)");
        }

        if (si.Success && SiPrefixes.TryGetValue(si.Groups[1].Value, out var factor))
        {
            var name = si.Groups[1].Value switch
            {
                "$" => "m",
                ".MILLI." => "mm",
                ".CENTI." => "cm",
                _ => si.Groups[1].Value.Trim('.').ToLowerInvariant() + "m",
            };
            return new StepHeader(factor, name, system);
        }

        return new StepHeader(null, Loc.T("알 수 없음"), system);
    }

    private static string ReadScanWindow(string path)
    {
        // The unit declaration normally sits at the end of the DATA section, so large files are read from both ends.
        using var file = File.OpenRead(path);
        if (file.Length <= MaxScanBytes)
        {
            var all = new byte[file.Length];
            file.ReadExactly(all);
            return Encoding.Latin1.GetString(all);
        }

        var buffer = new byte[MaxScanBytes / 2];
        file.ReadExactly(buffer);
        var start = Encoding.Latin1.GetString(buffer);
        file.Seek(-buffer.Length, SeekOrigin.End);
        file.ReadExactly(buffer);
        return start + Encoding.Latin1.GetString(buffer);
    }
}
