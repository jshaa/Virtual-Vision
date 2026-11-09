using VirtualVision.Application.Cad;
using Xunit;

namespace VirtualVision.Application.Tests;

/// <summary>Where the STEP/IGES converter comes from. Not run in parallel with itself: it reads an environment variable.</summary>
[Collection(nameof(CadRuntimeTests))]
public sealed class CadRuntimeTests
{
    private static (string Install, string User) Folders()
    {
        var root = Directory.CreateTempSubdirectory("vv-cadrt").FullName;
        var install = Path.Combine(root, "install");
        Directory.CreateDirectory(Path.Combine(install, "tools", "cad"));
        File.WriteAllText(Path.Combine(install, "tools", "cad", "cad_to_stl.py"), "# script");
        return (install, Path.Combine(root, "user"));
    }

    [Fact]
    public void BundledRuntime_IsUsed_WithoutAnySetup()
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(PythonCadConverter.PythonVariable)))
        {
            return; // The variable deliberately overrides everything; this PC sets it for the real-file tests.
        }

        var (install, user) = Folders();
        var bundled = Path.Combine(install, PythonCadConverter.BundledPython);
        Directory.CreateDirectory(Path.GetDirectoryName(bundled)!);
        File.WriteAllText(bundled, string.Empty);

        var converter = PythonCadConverter.Locate(user, install);

        Assert.Equal(bundled, converter.Python);
        Assert.True(converter.IsAvailable);
    }

    [Fact]
    public void WithoutABundle_FallsBackToTheSetupFolder_AndReportsItMissing()
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(PythonCadConverter.PythonVariable)))
        {
            return;
        }

        var (install, user) = Folders();

        var converter = PythonCadConverter.Locate(user, install);

        Assert.Equal(Path.Combine(user, "cad-python", "Scripts", "python.exe"), converter.Python);
        Assert.False(converter.IsAvailable);
    }
}
