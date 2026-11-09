using VirtualVision.Infrastructure.Plugins;
using Xunit;

namespace VirtualVision.Drivers.Tests;

/// <summary>Plugins in the machine-wide folder load only as approved.</summary>
public sealed class PluginTrustTests
{
    private static string BuiltPlugin(string name)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "VirtualVision.sln")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(directory!.FullName, "artifacts", "plugins", name);
    }

    private static (string Root, string Plugin, PluginAllowList List) MachineFolder()
    {
        var root = Directory.CreateTempSubdirectory("vv-trust").FullName;
        var plugin = Path.Combine(root, "plugins", "equipment");
        Directory.CreateDirectory(plugin);
        foreach (var file in Directory.GetFiles(BuiltPlugin("VirtualVision.Drivers.Equipment")))
        {
            File.Copy(file, Path.Combine(plugin, Path.GetFileName(file)));
        }

        return (root, plugin, new PluginAllowList(Path.Combine(root, "plugins-allowed.json")));
    }

    [Fact]
    public void UnapprovedPlugin_IsRefused_BeforeItsCodeLoads()
    {
        var (root, _, list) = MachineFolder();

        var result = new PluginLoader().LoadAll(Path.Combine(root, "plugins"), list);

        Assert.Empty(result.Plugins);
        Assert.Contains("vv plugins trust", Assert.Single(result.Failures).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void ApprovedPlugin_Loads()
    {
        var (root, plugin, list) = MachineFolder();
        list.Allow(plugin, "equipment.static", DateTime.UtcNow);

        var result = new PluginLoader().LoadAll(Path.Combine(root, "plugins"), list);

        Assert.Empty(result.Failures);
        Assert.Equal("equipment.static", Assert.Single(result.Plugins).Manifest.Id);
    }

    [Fact]
    public void ChangedOrAddedFiles_NeedANewApproval()
    {
        var (_, plugin, list) = MachineFolder();
        list.Allow(plugin, "equipment.static", DateTime.UtcNow);
        Assert.True(list.IsAllowed(plugin, "equipment.static"));

        File.WriteAllText(Path.Combine(plugin, "extra.dll"), "not approved");
        Assert.False(list.IsAllowed(plugin, "equipment.static"));

        File.Delete(Path.Combine(plugin, "extra.dll"));
        Assert.True(list.IsAllowed(plugin, "equipment.static"));

        File.AppendAllText(Path.Combine(plugin, "plugin.json"), " ");
        Assert.False(list.IsAllowed(plugin, "equipment.static"));
    }

    [Fact]
    public void ApprovalIsForOneId_AndReapprovingReplacesIt()
    {
        var (_, plugin, list) = MachineFolder();
        list.Allow(plugin, "equipment.static", DateTime.UtcNow);

        Assert.False(list.IsAllowed(plugin, "someone.else"));

        File.AppendAllText(Path.Combine(plugin, "plugin.json"), " ");
        list.Allow(plugin, "equipment.static", DateTime.UtcNow);
        Assert.True(list.IsAllowed(plugin, "equipment.static"));
        Assert.Single(list.Entries());
    }

    [Fact]
    public void DamagedList_ApprovesNothing()
    {
        var (root, plugin, _) = MachineFolder();
        var file = Path.Combine(root, "broken.json");
        File.WriteAllText(file, "{ not json");

        Assert.False(new PluginAllowList(file).IsAllowed(plugin, "equipment.static"));
    }

    // The application, vv and vv diag all load through here, so a refused machine-wide plugin shows up in each of them.
    [Fact]
    public void ProductPlugins_LoadsBundledOnes_AndReportsUnapprovedMachineWideOnes()
    {
        var (root, _, _) = MachineFolder();
        var paths = new VirtualVision.Infrastructure.Hosting.AppPaths(root, root);
        var install = Path.GetDirectoryName(Path.GetDirectoryName(BuiltPlugin("x"))!)!;

        var result = ProductPlugins.Load(paths, _ => true, install);

        Assert.Equal(7, result.Plugins.Count);
        Assert.Contains("vv plugins trust", Assert.Single(result.Failures).Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void BundledPlugins_NeedNoApproval()
    {
        var result = new PluginLoader().LoadAll(Path.GetDirectoryName(BuiltPlugin("x"))!);

        Assert.Empty(result.Failures);
        Assert.Equal(7, result.Plugins.Count);
    }
}
