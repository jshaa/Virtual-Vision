using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VirtualVision.Application.Projects;

/// <summary>A project kept by autosave because it had unsaved changes.</summary>
/// <param name="File">The recovery copy.</param>
/// <param name="OriginalPath">The project file it belongs to, or null for a project never saved.</param>
/// <param name="ProjectName">The project's name.</param>
/// <param name="SavedAtUtc">When the copy was written.</param>
/// <param name="Owner">Identifies the run that wrote it, so a copy still being kept by another open window is not offered as lost.</param>
public sealed record RecoveryEntry(string File, string? OriginalPath, string ProjectName, DateTime SavedAtUtc, string Owner);

/// <summary>
/// Keeps copies of projects with unsaved changes, so a crash or power cut loses at most the last few minutes. Copies are
/// written next to each other in one folder, never over the user's file, and removed once the project is saved, closed
/// or the changes are discarded.
/// </summary>
/// <remarks>
/// A copy holds the project exactly as it is in memory, so CAD paths stay relative to the original project file; a
/// restored project must be edited under its original path for them to resolve.
/// </remarks>
public sealed class RecoveryStore
{
    private static readonly JsonSerializerOptions MetaOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _directory;
    private readonly string _owner;

    /// <summary>Creates the store.</summary>
    /// <param name="directory">The folder for recovery copies.</param>
    /// <param name="owner">Identifies this run, such as its session marker's file name. Unique among runs open at once.</param>
    public RecoveryStore(string directory, string owner)
    {
        _directory = directory;
        _owner = owner;
    }

    /// <summary>Writes or replaces the copy of a project.</summary>
    /// <param name="project">The project.</param>
    /// <param name="originalPath">Its file, or null when never saved.</param>
    /// <param name="utcNow">The current time.</param>
    /// <returns>The copy.</returns>
    public string Save(ProjectDefinition project, string? originalPath, DateTime utcNow)
    {
        ArgumentNullException.ThrowIfNull(project);
        Directory.CreateDirectory(_directory);
        var key = Key(originalPath);
        var file = Path.Combine(_directory, key + ProjectStore.Extension);
        Atomic(file, JsonSerializer.Serialize(project, DefinitionJson.Options));
        Atomic(Path.Combine(_directory, key + ".json"), JsonSerializer.Serialize(new Meta(originalPath, project.Name, utcNow, _owner), MetaOptions));
        return file;
    }

    /// <summary>Removes the copy of a project, after it was saved or its changes were discarded.</summary>
    /// <param name="originalPath">Its file, or null when never saved.</param>
    public void Discard(string? originalPath) => Remove(Key(originalPath));

    /// <summary>Removes a listed copy.</summary>
    /// <param name="entry">The copy.</param>
    public void Discard(RecoveryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Remove(Path.GetFileNameWithoutExtension(entry.File));
    }

    /// <summary>Lists the copies left by earlier runs and this one, newest first. Unreadable ones are skipped.</summary>
    /// <returns>The copies.</returns>
    public IReadOnlyList<RecoveryEntry> List()
    {
        if (!Directory.Exists(_directory))
        {
            return [];
        }

        var entries = new List<RecoveryEntry>();
        foreach (var file in Directory.EnumerateFiles(_directory, "*" + ProjectStore.Extension))
        {
            try
            {
                var meta = JsonSerializer.Deserialize<Meta>(File.ReadAllText(Path.ChangeExtension(file, ".json")), MetaOptions);
                if (meta is not null)
                {
                    entries.Add(new RecoveryEntry(file, meta.OriginalPath, meta.ProjectName, meta.SavedAtUtc, meta.Owner ?? string.Empty));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // Half-written or damaged: nothing useful to offer.
            }
        }

        return entries.OrderByDescending(e => e.SavedAtUtc).ToList();
    }

    /// <summary>Reads a copy back.</summary>
    /// <param name="entry">The copy.</param>
    /// <returns>The project.</returns>
    /// <exception cref="DefinitionException">The copy is damaged.</exception>
    public static ProjectDefinition Load(RecoveryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return ProjectStore.Load(entry.File);
    }

    // A saved project always maps to the same copy. A never-saved one gets a copy per run, so two windows on new projects
    // cannot overwrite each other.
    private string Key(string? originalPath) => originalPath is null
        ? "untitled-" + string.Concat(_owner.Select(c => char.IsLetterOrDigit(c) ? c : '-'))
        : "project-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(originalPath).ToUpperInvariant())))[..16];

    private void Remove(string key)
    {
        foreach (var file in new[] { Path.Combine(_directory, key + ProjectStore.Extension), Path.Combine(_directory, key + ".json") })
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static void Atomic(string path, string content)
    {
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, content);
        File.Move(temporary, path, overwrite: true);
    }

    private sealed record Meta(string? OriginalPath, string ProjectName, DateTime SavedAtUtc, string? Owner);
}
