using VirtualVision.Infrastructure.Hosting;

namespace VirtualVision.Infrastructure.Plugins;

/// <summary>
/// Loads every plugin the product uses, the same way in the application, <c>vv</c> and its diagnostics: those shipped
/// next to the executable, then those in the machine-wide folder that an administrator approved.
/// </summary>
public static class ProductPlugins
{
    /// <summary>Loads the plugins.</summary>
    /// <param name="paths">The data folders, for the machine-wide plugins and their approvals.</param>
    /// <param name="isLicensed">Decides whether a plugin requiring a license feature may load.</param>
    /// <param name="installDirectory">The folder holding the executable. Defaults to the running application's.</param>
    /// <returns>All loaded plugins and all failures, shipped ones first.</returns>
    public static PluginLoadResult Load(AppPaths paths, Func<PluginManifest, bool> isLicensed, string? installDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var loader = new PluginLoader(isLicensed);
        var bundled = loader.LoadAll(Path.Combine(installDirectory ?? AppContext.BaseDirectory, "plugins"));
        var machineWide = loader.LoadAll(paths.MachinePluginDirectory, new PluginAllowList(paths.PluginAllowListFile));
        return new PluginLoadResult([.. bundled.Plugins, .. machineWide.Plugins], [.. bundled.Failures, .. machineWide.Failures]);
    }
}
