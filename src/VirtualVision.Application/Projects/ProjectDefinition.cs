using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using VirtualVision.Abstractions;
using VirtualVision.Application.Cad;
using VirtualVision.Infrastructure.Localization;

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

/// <summary>
/// A CAD model shown for a device. The real size is stored with it, so the layout stays correct to scale even when the
/// CAD file is missing or has not finished loading.
/// </summary>
public sealed class ModelReference
{
    /// <summary>The CAD file. Saved relative to the project file when both are on the same drive.</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>Millimeters per unit of the mesh. STEP and IGES meshes are always 1, because the kernel converts while reading.</summary>
    public double MillimetersPerUnit { get; set; } = 1;

    /// <summary>Which axis of the file points up.</summary>
    public UpAxis Up { get; set; } = UpAxis.PlusZ;

    /// <summary>Real width (plant X).</summary>
    public double WidthMm { get; set; }

    /// <summary>Real depth (plant Y).</summary>
    public double DepthMm { get; set; }

    /// <summary>Real height (plant Z).</summary>
    public double HeightMm { get; set; }

    /// <summary>The real size, or null when the reference holds none.</summary>
    [JsonIgnore]
    public Dimensions3D? RealSize => WidthMm > 0 && DepthMm > 0 && HeightMm > 0 ? new Dimensions3D(WidthMm, DepthMm, HeightMm) : null;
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

    /// <summary>The size the layout should use: the CAD model's real size when there is one, otherwise the type's.</summary>
    /// <param name="typeSize">The device type's nominal size.</param>
    /// <returns>The size.</returns>
    public Dimensions3D RealSize(Dimensions3D typeSize) => Model?.RealSize ?? typeSize;
}

/// <summary>A saved line design: which devices exist, where they stand and how they are configured.</summary>
public sealed class ProjectDefinition
{
    /// <summary>The schema version this code reads and writes.</summary>
    public const string CurrentSchema = "vv.project/1";

    /// <summary>The format name in <see cref="Schema"/>.</summary>
    public const string SchemaKind = "vv.project";

    /// <summary>The format version this code reads and writes.</summary>
    public const int CurrentVersion = 1;

    /// <summary>Schema version of the file.</summary>
    public string Schema { get; set; } = CurrentSchema;

    /// <summary>Project name.</summary>
    public string Name { get; set; } = Loc.T("새 프로젝트");

    /// <summary>Length unit of all poses. Only "mm" is supported.</summary>
    public string Units { get; set; } = "mm";

    /// <summary>Default seed for runs of this project.</summary>
    public ulong Seed { get; set; } = 1;

    /// <summary>The placed devices.</summary>
    public List<DeviceDefinition> Devices { get; set; } = [];

    /// <summary>
    /// Reactions that run by themselves while the project runs, such as a virtual PLC answering a request bit. Null (the
    /// default) is left out of the file, so projects without rules are written as before.
    /// </summary>
    public List<VirtualVision.Application.Rules.RuleDefinition>? Rules { get; set; }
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
    /// <summary>
    /// Options for project and scenario files: comments and trailing commas allowed, Korean text kept readable. A setting
    /// the format does not know is an error, so a misspelling such as "equalValue" is reported instead of silently
    /// falling back to a default.
    /// </summary>
    public static JsonSerializerOptions Options { get; } = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            AllowOutOfOrderMetadataProperties = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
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

    /// <summary>
    /// Upgrade steps keyed by the format version they upgrade from (see <see cref="FileFormat"/>). Empty while the
    /// format is at version 1.
    /// </summary>
    internal static readonly IReadOnlyDictionary<int, Action<System.Text.Json.Nodes.JsonObject>> Upgrades =
        new Dictionary<int, Action<System.Text.Json.Nodes.JsonObject>>();

    /// <summary>Reads a project file.</summary>
    /// <param name="path">The file to read.</param>
    /// <returns>The validated project.</returns>
    /// <exception cref="DefinitionException">The file is malformed or inconsistent.</exception>
    public static ProjectDefinition Load(string path)
    {
        ProjectDefinition? project;
        try
        {
            var json = File.ReadAllText(path);
            json = FileFormat.UpgradeIfOlder(json, path, ProjectDefinition.SchemaKind, ProjectDefinition.CurrentVersion, Upgrades, Loc.T("프로젝트")) ?? json;
            project = JsonSerializer.Deserialize<ProjectDefinition>(json, DefinitionJson.Options);
        }
        catch (JsonException ex)
        {
            throw new DefinitionException(path, [Loc.F("JSON 오류 ({0}행): {1}", ex.LineNumber + 1, ex.Message)]);
        }

        if (project is null)
        {
            throw new DefinitionException(path, [Loc.T("파일이 비어 있습니다.")]);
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

        // Relative links keep working when a project folder and its CAD files are moved or copied together.
        var originals = project.Devices.Where(d => d.Model is not null).Select(d => (d.Model!, d.Model!.Path)).ToList();
        foreach (var (model, original) in originals)
        {
            model.Path = ToRelative(original, directory);
        }

        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(project, DefinitionJson.Options));
        }
        finally
        {
            foreach (var (model, original) in originals)
            {
                model.Path = original;
            }
        }

        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>Finds a model's file from how it is stored in a project.</summary>
    /// <param name="modelPath">The stored path.</param>
    /// <param name="projectFile">The project file, if the project has been saved.</param>
    /// <returns>The full path.</returns>
    public static string ResolveModelPath(string modelPath, string? projectFile)
    {
        ArgumentNullException.ThrowIfNull(modelPath);
        if (Path.IsPathRooted(modelPath) || projectFile is null)
        {
            return modelPath;
        }

        return Path.GetFullPath(modelPath, Path.GetDirectoryName(Path.GetFullPath(projectFile))!);
    }

    private static string ToRelative(string path, string directory)
    {
        if (!Path.IsPathRooted(path) || !string.Equals(Path.GetPathRoot(path), Path.GetPathRoot(directory), StringComparison.OrdinalIgnoreCase))
        {
            return path;
        }

        return Path.GetRelativePath(directory, path);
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
            errors.Add(Loc.F("지원하지 않는 단위입니다: {0}", project.Units));
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var device in project.Devices)
        {
            if (string.IsNullOrWhiteSpace(device.Id))
            {
                errors.Add(Loc.T("id가 없는 디바이스가 있습니다."));
            }
            else if (!seen.Add(device.Id))
            {
                errors.Add(Loc.F("디바이스 id가 중복됩니다: {0}", device.Id));
            }

            if (string.IsNullOrWhiteSpace(device.Type))
            {
                errors.Add(Loc.F("디바이스 '{0}'에 type이 없습니다.", device.Id));
            }
        }

        return errors;
    }

    private static void Migrate(ProjectDefinition project, string path)
    {
        // FileFormat has already upgraded older files, so anything else here is a file that names no version properly.
        if (project.Schema != ProjectDefinition.CurrentSchema)
        {
            throw new DefinitionException(path, [Loc.F("지원하지 않는 프로젝트 버전입니다: {0}", project.Schema)]);
        }
    }
}
