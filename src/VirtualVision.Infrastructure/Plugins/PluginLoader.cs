using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using VirtualVision.Abstractions;

namespace VirtualVision.Infrastructure.Plugins;

/// <summary>The contents of a plugin's plugin.json file.</summary>
public sealed class PluginManifest
{
    /// <summary>Unique plugin id.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Name shown to the user.</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>Plugin version.</summary>
    public string Version { get; set; } = string.Empty;

    /// <summary>Major version of the Abstractions assembly the plugin was built against.</summary>
    public int AbstractionsMajor { get; set; }

    /// <summary>File name of the entry assembly.</summary>
    public string Assembly { get; set; } = string.Empty;

    /// <summary>Full name of the type implementing <see cref="IDriver"/>.</summary>
    public string EntryType { get; set; } = string.Empty;

    /// <summary>License feature required to enable the plugin, if any.</summary>
    public string? RequiredLicenseFeature { get; set; }
}

/// <summary>A successfully loaded plugin.</summary>
/// <param name="Manifest">The plugin's manifest.</param>
/// <param name="Driver">The plugin's driver instance.</param>
/// <param name="Directory">The directory it was loaded from.</param>
public sealed record LoadedPlugin(PluginManifest Manifest, IDriver Driver, string Directory);

/// <summary>A plugin that was not loaded, with the reason to show the user.</summary>
/// <param name="Directory">The plugin directory.</param>
/// <param name="Reason">Why it was not loaded.</param>
public sealed record PluginLoadFailure(string Directory, string Reason);

/// <summary>The outcome of scanning a plugins folder.</summary>
/// <param name="Plugins">Plugins that loaded.</param>
/// <param name="Failures">Plugins that did not. These never stop the application.</param>
public sealed record PluginLoadResult(IReadOnlyList<LoadedPlugin> Plugins, IReadOnlyList<PluginLoadFailure> Failures);

/// <summary>
/// Loads driver plugins, each into its own <see cref="AssemblyLoadContext"/>, so that plugins can carry conflicting
/// dependency versions. A broken plugin is reported and skipped. Plugins run in-process and are not sandboxed: code
/// that may crash natively belongs in a separate driver host process.
/// </summary>
public sealed class PluginLoader
{
    private static readonly JsonSerializerOptions ManifestOptions = new(JsonSerializerDefaults.Web);
    private readonly Func<PluginManifest, bool> _isLicensed;

    /// <summary>Creates a loader.</summary>
    /// <param name="isLicensed">Decides whether a plugin requiring a license feature may load. Defaults to allowing all.</param>
    public PluginLoader(Func<PluginManifest, bool>? isLicensed = null)
    {
        _isLicensed = isLicensed ?? (static _ => true);
    }

    /// <summary>Loads every plugin directly under a folder. A missing folder yields an empty result.</summary>
    /// <param name="pluginsRoot">The folder holding one subfolder per plugin.</param>
    /// <param name="allowList">
    /// When given, only plugins approved there load. Used for folders that more people can write than the install folder.
    /// </param>
    /// <returns>The loaded plugins and the failures.</returns>
    public PluginLoadResult LoadAll(string pluginsRoot, PluginAllowList? allowList = null)
    {
        var plugins = new List<LoadedPlugin>();
        var failures = new List<PluginLoadFailure>();
        if (!Directory.Exists(pluginsRoot))
        {
            return new PluginLoadResult(plugins, failures);
        }

        // Sorted so that plugin order, and therefore palette order, does not depend on the file system.
        foreach (var directory in Directory.GetDirectories(pluginsRoot).Order(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(Path.Combine(directory, "plugin.json")))
            {
                continue;
            }

            try
            {
                plugins.Add(LoadOne(directory, allowList));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                failures.Add(new PluginLoadFailure(directory, Describe(ex)));
            }
        }

        return new PluginLoadResult(plugins, failures);
    }

    private static string Describe(Exception ex) =>
        ex is TargetInvocationException { InnerException: { } inner } ? inner.Message : ex.Message;

    private LoadedPlugin LoadOne(string directory, PluginAllowList? allowList)
    {
        var manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(Path.Combine(directory, "plugin.json")), ManifestOptions)
            ?? throw new InvalidDataException("plugin.json is empty.");
        if (string.IsNullOrWhiteSpace(manifest.Assembly) || string.IsNullOrWhiteSpace(manifest.EntryType))
        {
            throw new InvalidDataException("plugin.json must name an assembly and an entryType.");
        }

        var hostMajor = typeof(IDriver).Assembly.GetName().Version?.Major ?? 0;
        if (manifest.AbstractionsMajor != hostMajor)
        {
            throw new InvalidDataException($"Built for Abstractions {manifest.AbstractionsMajor}.x, but this host provides {hostMajor}.x.");
        }

        // Checked before any of the plugin's code is loaded.
        if (allowList is not null && !allowList.IsAllowed(directory, manifest.Id))
        {
            throw new UnauthorizedAccessException(
                $"Plugin '{manifest.Id}' is not approved on this PC, or its files changed since it was approved. An administrator can approve it with: vv plugins trust \"{directory}\"");
        }

        if (manifest.RequiredLicenseFeature is not null && !_isLicensed(manifest))
        {
            throw new UnauthorizedAccessException($"The license does not include the feature '{manifest.RequiredLicenseFeature}'.");
        }

        var assemblyPath = Path.GetFullPath(Path.Combine(directory, manifest.Assembly));
        if (!File.Exists(assemblyPath))
        {
            throw new FileNotFoundException($"The assembly '{manifest.Assembly}' was not found.");
        }

        var context = new PluginLoadContext(assemblyPath);
        var assembly = context.LoadFromAssemblyPath(assemblyPath);
        var entryType = assembly.GetType(manifest.EntryType)
            ?? throw new TypeLoadException($"The type '{manifest.EntryType}' was not found.");
        if (Activator.CreateInstance(entryType) is not IDriver driver)
        {
            throw new InvalidCastException($"The type '{manifest.EntryType}' does not implement IDriver from this host's Abstractions.");
        }

        return new LoadedPlugin(manifest, driver, directory);
    }

    private sealed class PluginLoadContext : AssemblyLoadContext
    {
        private static readonly string SharedAssembly = typeof(IDriver).Assembly.GetName().Name!;
        private readonly AssemblyDependencyResolver _resolver;

        public PluginLoadContext(string assemblyPath)
            : base(Path.GetFileNameWithoutExtension(assemblyPath), isCollectible: false)
        {
            _resolver = new AssemblyDependencyResolver(assemblyPath);
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            // Abstractions must resolve to the host's copy, or casts to its interfaces would fail.
            if (string.Equals(assemblyName.Name, SharedAssembly, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var path = _resolver.ResolveAssemblyToPath(assemblyName);
            return path is null ? null : LoadFromAssemblyPath(path);
        }

        protected override nint LoadUnmanagedDll(string unmanagedDllName)
        {
            var path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            return path is null ? nint.Zero : LoadUnmanagedDllFromPath(path);
        }
    }
}

/// <summary>Finds which driver provides each device type.</summary>
public sealed class DriverRegistry
{
    private readonly Dictionary<string, IDriver> _byType = new(StringComparer.Ordinal);
    private readonly List<DeviceTypeDescriptor> _types = [];

    /// <summary>Creates a registry. When two drivers declare the same type id, the first wins and the other is reported.</summary>
    /// <param name="drivers">The available drivers.</param>
    public DriverRegistry(IEnumerable<IDriver> drivers)
    {
        var conflicts = new List<string>();
        foreach (var driver in drivers)
        {
            foreach (var type in driver.DeviceTypes)
            {
                if (_byType.TryAdd(type.Id, driver))
                {
                    _types.Add(type);
                }
                else
                {
                    conflicts.Add($"Device type '{type.Id}' from '{driver.Manifest.Id}' was ignored: already provided by '{_byType[type.Id].Manifest.Id}'.");
                }
            }
        }

        Conflicts = conflicts;
    }

    /// <summary>All available device types, for the palette.</summary>
    public IReadOnlyList<DeviceTypeDescriptor> DeviceTypes => _types;

    /// <summary>Duplicate type ids found while building the registry.</summary>
    public IReadOnlyList<string> Conflicts { get; }

    /// <summary>Finds the driver for a device type.</summary>
    /// <param name="typeId">The device type id.</param>
    /// <returns>The driver.</returns>
    /// <exception cref="KeyNotFoundException">No loaded plugin provides this type.</exception>
    public IDriver GetDriver(string typeId) =>
        _byType.TryGetValue(typeId, out var driver)
            ? driver
            : throw new KeyNotFoundException($"No loaded plugin provides the device type '{typeId}'.");
}
