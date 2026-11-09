using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VirtualVision.Infrastructure.Plugins;

/// <summary>An approved plugin: its id and the exact content that was approved.</summary>
/// <param name="Id">The plugin id from plugin.json.</param>
/// <param name="Digest">The digest of every file in its folder, see <see cref="PluginAllowList.Digest"/>.</param>
/// <param name="ApprovedUtc">When it was approved.</param>
public sealed record AllowedPlugin(string Id, string Digest, DateTime ApprovedUtc);

/// <summary>
/// Plugins approved to load from the machine-wide plugins folder. Plugins run inside the application with the user's
/// rights, and that folder can be written by more people than the install folder, so a plugin there loads only when the
/// exact files that were approved are still there: changing any file, or adding one, needs a new approval.
/// </summary>
/// <remarks>
/// This keeps unapproved or altered code out; it is not a sandbox. The list must be protected like the plugins folder
/// itself (writable by administrators only, which the installer sets up). Signature checking can replace it once there is
/// a code signing certificate.
/// </remarks>
public sealed class PluginAllowList
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _file;

    /// <summary>Opens the list.</summary>
    /// <param name="file">The list file. It may not exist yet.</param>
    public PluginAllowList(string file)
    {
        _file = file;
    }

    /// <summary>The approved plugins. An unreadable list approves nothing.</summary>
    /// <returns>The entries.</returns>
    public IReadOnlyList<AllowedPlugin> Entries()
    {
        try
        {
            return File.Exists(_file) ? JsonSerializer.Deserialize<List<AllowedPlugin>>(File.ReadAllText(_file), Options) ?? [] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    /// <summary>Asks whether a plugin folder holds exactly what was approved for that plugin id.</summary>
    /// <param name="directory">The plugin's folder.</param>
    /// <param name="id">The plugin id from its plugin.json.</param>
    /// <returns>True when approved and unchanged.</returns>
    public bool IsAllowed(string directory, string id)
    {
        var digest = Digest(directory);
        return Entries().Any(e => string.Equals(e.Id, id, StringComparison.Ordinal) && string.Equals(e.Digest, digest, StringComparison.Ordinal));
    }

    /// <summary>Approves a plugin folder as it is now, replacing any earlier approval of the same id.</summary>
    /// <param name="directory">The plugin's folder.</param>
    /// <param name="id">The plugin id from its plugin.json.</param>
    /// <param name="utcNow">The current time.</param>
    /// <returns>The approval.</returns>
    public AllowedPlugin Allow(string directory, string id, DateTime utcNow)
    {
        var entry = new AllowedPlugin(id, Digest(directory), utcNow);
        var entries = Entries().Where(e => !string.Equals(e.Id, id, StringComparison.Ordinal)).Append(entry).OrderBy(e => e.Id, StringComparer.Ordinal).ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_file))!);
        var temporary = _file + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(entries, Options));
        File.Move(temporary, _file, overwrite: true);
        return entry;
    }

    /// <summary>
    /// Fingerprints every file in a plugin folder and its subfolders: names and contents. Any changed, added or removed
    /// file gives a different value.
    /// </summary>
    /// <param name="directory">The plugin's folder.</param>
    /// <returns>The SHA-256 digest as hex.</returns>
    public static string Digest(string directory)
    {
        var root = Path.GetFullPath(directory);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(f => (Full: f, Relative: Path.GetRelativePath(root, f).Replace('\\', '/').ToLowerInvariant()))
            .OrderBy(f => f.Relative, StringComparer.Ordinal))
        {
            digest.AppendData(Encoding.UTF8.GetBytes(file.Relative + "\0"));
            using var stream = File.OpenRead(file.Full);
            digest.AppendData(SHA256.HashData(stream));
        }

        return Convert.ToHexStringLower(digest.GetCurrentHash());
    }
}
