using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace VirtualVision.Application.Projects;

/// <summary>Position of a device on the line, in millimeters. X and Y are the floor plane, Z is height.</summary>
public sealed class Pose
{
    /// <summary>Position along X.</summary>
    public double X { get; set; }

    /// <summary>Position along Y.</summary>
    public double Y { get; set; }

    /// <summary>Height above the floor.</summary>
    public double Z { get; set; }

    /// <summary>Rotation about the vertical axis, in degrees.</summary>
    public double YawDeg { get; set; }

    /// <summary>Copies the pose.</summary>
    /// <returns>An independent copy.</returns>
    public Pose Clone() => new() { X = X, Y = Y, Z = Z, YawDeg = YawDeg };
}

/// <summary>A protocol face requested for a device.</summary>
public sealed class FaceDefinition
{
    /// <summary>Protocol name, such as "modbus-tcp".</summary>
    public string Protocol { get; set; } = string.Empty;

    /// <summary>Face-defined settings.</summary>
    public JsonObject? Settings { get; set; }
}

/// <summary>A 3D model shown for a device.</summary>
public sealed class ModelReference
{
    /// <summary>Mesh file path, relative to the project file when possible.</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>Millimeters per unit of the source file. CAD exports are usually 1 (mm); some use 1000 (m) or 25.4 (inch).</summary>
    public double MillimetersPerUnit { get; set; } = 1;
}

/// <summary>One device placed in a project.</summary>
public sealed class DeviceDefinition
{
    /// <summary>Unique id within the project.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Device type id, as provided by a plugin.</summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>Name shown to the user.</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>Position on the line.</summary>
    public Pose Pose { get; set; } = new();

    /// <summary>Driver-defined settings.</summary>
    public JsonObject? Settings { get; set; }

    /// <summary>Protocol faces to expose.</summary>
    public List<FaceDefinition> Faces { get; set; } = [];

    /// <summary>Optional 3D model replacing the default shape.</summary>
    public ModelReference? Model { get; set; }
}

/// <summary>A saved line design: which devices exist, where they stand and how they are configured.</summary>
public sealed class ProjectDefinition
{
    /// <summary>The schema version this code reads and writes.</summary>
    public const string CurrentSchema = "vv.project/1";

    /// <summary>Schema version of the file.</summary>
    public string Schema { get; set; } = CurrentSchema;

    /// <summary>Project name.</summary>
    public string Name { get; set; } = "새 프로젝트";

    /// <summary>Length unit of all poses. Only "mm" is supported.</summary>
    public string Units { get; set; } = "mm";

    /// <summary>Default seed for runs of this project.</summary>
    public ulong Seed { get; set; } = 1;

    /// <summary>The placed devices.</summary>
    public List<DeviceDefinition> Devices { get; set; } = [];
}

/// <summary>A project or scenario file that could not be used, with every problem found.</summary>
public sealed class DefinitionException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="source">The file or object that is invalid.</param>
    /// <param name="errors">Everything wrong with it, in terms the user can act on.</param>
    public DefinitionException(string source, IReadOnlyList<string> errors)
        : base($"{source}: {string.Join(" / ", errors)}")
    {
        Errors = errors;
    }

    /// <summary>Everything wrong with the definition.</summary>
    public IReadOnlyList<string> Errors { get; }
}

/// <summary>Shared JSON settings for all files users edit by hand.</summary>
public static class DefinitionJson
{
    /// <summary>Options for project and scenario files: comments and trailing commas allowed, Korean text kept readable.</summary>
    public static JsonSerializerOptions Options { get; } = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            AllowOutOfOrderMetadataProperties = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }
}

/// <summary>Reads and writes project files.</summary>
public static class ProjectStore
{
    /// <summary>The file extension of project files.</summary>
    public const string Extension = ".vvproj";

    /// <summary>Reads a project file.</summary>
    /// <param name="path">The file to read.</param>
    /// <returns>The validated project.</returns>
    /// <exception cref="DefinitionException">The file is malformed or inconsistent.</exception>
    public static ProjectDefinition Load(string path)
    {
        ProjectDefinition? project;
        try
        {
            project = JsonSerializer.Deserialize<ProjectDefinition>(File.ReadAllText(path), DefinitionJson.Options);
        }
        catch (JsonException ex)
        {
            throw new DefinitionException(path, [$"JSON 오류 ({ex.LineNumber + 1}행): {ex.Message}"]);
        }

        if (project is null)
        {
            throw new DefinitionException(path, ["파일이 비어 있습니다."]);
        }

        Migrate(project, path);
        var errors = Validate(project);
        return errors.Count > 0 ? throw new DefinitionException(path, errors) : project;
    }

    /// <summary>Writes a project file atomically, so a crash during save cannot destroy the previous version.</summary>
    /// <param name="path">The file to write.</param>
    /// <param name="project">The project.</param>
    public static void Save(string path, ProjectDefinition project)
    {
        ArgumentNullException.ThrowIfNull(project);
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, Path.GetFileName(path) + ".tmp");
        File.WriteAllText(temporary, JsonSerializer.Serialize(project, DefinitionJson.Options));
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>Checks a project's internal consistency.</summary>
    /// <param name="project">The project.</param>
    /// <returns>Every problem found, empty when valid.</returns>
    public static IReadOnlyList<string> Validate(ProjectDefinition project)
    {
        ArgumentNullException.ThrowIfNull(project);
        var errors = new List<string>();
        if (project.Units != "mm")
        {
            errors.Add($"지원하지 않는 단위입니다: {project.Units}");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var device in project.Devices)
        {
            if (string.IsNullOrWhiteSpace(device.Id))
            {
                errors.Add("id가 없는 디바이스가 있습니다.");
            }
            else if (!seen.Add(device.Id))
            {
                errors.Add($"디바이스 id가 중복됩니다: {device.Id}");
            }

            if (string.IsNullOrWhiteSpace(device.Type))
            {
                errors.Add($"디바이스 '{device.Id}'에 type이 없습니다.");
            }
        }

        return errors;
    }

    private static void Migrate(ProjectDefinition project, string path)
    {
        // Older schema versions get converted here as the format evolves.
        if (project.Schema != ProjectDefinition.CurrentSchema)
        {
            throw new DefinitionException(path, [$"지원하지 않는 프로젝트 버전입니다: {project.Schema}"]);
        }
    }
}
