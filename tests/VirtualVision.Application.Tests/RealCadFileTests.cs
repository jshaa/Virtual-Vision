using VirtualVision.Application.Cad;
using Xunit;

namespace VirtualVision.Application.Tests;

/// <summary>Runs only where the customer's sample CAD folder exists. Skipped elsewhere, and reported as skipped.</summary>
public sealed class RealCadFactAttribute : TheoryAttribute
{
    /// <summary>The folder holding the sample files.</summary>
    public const string Root = @"D:\[virtual]";

    public RealCadFactAttribute()
    {
        if (!Directory.Exists(Root))
        {
            Skip = "The sample CAD folder is not on this PC.";
        }
    }
}

/// <summary>Skipped unless the CAD kernel is installed, because converting real STEP files needs it.</summary>
public sealed class RealStepFactAttribute : TheoryAttribute
{
    public RealStepFactAttribute()
    {
        if (!Directory.Exists(RealCadFactAttribute.Root))
        {
            Skip = "The sample CAD folder is not on this PC.";
        }
        else if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(PythonCadConverter.PythonVariable)))
        {
            Skip = $"Set {PythonCadConverter.PythonVariable} to a Python with the CAD kernel to run this.";
        }
    }
}

/// <summary>Checks the sizes of real equipment files against what they should measure.</summary>
public sealed class RealCadFileTests
{
    private static string Sample(string relative) => Path.Combine(RealCadFactAttribute.Root, relative);

    private static CadLibrary Library()
    {
        var converter = new PythonCadConverter(
            Environment.GetEnvironmentVariable(PythonCadConverter.PythonVariable),
            Path.Combine(AppContext.BaseDirectory, "tools", "cad", "cad_to_stl.py"));
        return new CadLibrary(Directory.CreateTempSubdirectory("vv-real-cad").FullName, converter);
    }

    /// <summary>Unitless SolidWorks STL files: suggestions must land on the true size with the height on top.</summary>
    [RealCadFact]
    [InlineData(@"etc\3톤 프레스_re.STL", 820, 720, 1900)]
    [InlineData(@"etc\작업테이블.STL", 800, 600, 700)]
    public async Task SolidWorksStl_LandsAtRealSize_WithHeightUp(string file, double width, double depth, double height)
    {
        var found = await Library().InspectAsync(Sample(file));

        var size = CadTransform.RealSize(found.Bounds, found.SuggestedMillimetersPerUnit, found.SuggestedUp);

        Assert.False(found.DeclaresUnit);
        Assert.Equal(UpAxis.PlusY, found.SuggestedUp);
        Assert.Equal(width, size.WidthMm, 1);
        Assert.Equal(depth, size.DepthMm, 1);
        Assert.Equal(height, size.HeightMm, 1);
    }

    [RealCadFact]
    [InlineData(@"camera\Zivid 3.stl", 335.6, 69.8, 132.5)]
    public async Task OtherStl_KeepsItsAxes(string file, double width, double depth, double height)
    {
        var found = await Library().InspectAsync(Sample(file));

        var size = CadTransform.RealSize(found.Bounds, found.SuggestedMillimetersPerUnit, found.SuggestedUp);

        Assert.Equal(242_598, found.TriangleCount);
        Assert.Equal(width, size.WidthMm, 0);
        Assert.Equal(depth, size.DepthMm, 0);
        Assert.Equal(height, size.HeightMm, 0);
    }

    /// <summary>The RealSense D555 is published as 167 x 42 x 48 mm.</summary>
    [RealStepFact]
    [InlineData(@"camera\D555_SOLID_SOC.STEP")]
    public async Task Step_D555_MatchesPublishedSize(string file)
    {
        var found = await Library().InspectAsync(Sample(file));

        Assert.True(found.DeclaresUnit);
        Assert.Equal("mm", found.DeclaredUnitName);
        Assert.Contains("SolidWorks", found.OriginatingSystem);
        Assert.Equal(167, found.Bounds.SizeX, 0);
        Assert.Equal(42, found.Bounds.SizeY, 0);
        Assert.Equal(48, found.Bounds.SizeZ, 0);
    }

    /// <summary>The MG400 base is published as 190 x 190 mm. Its path also tests Korean and Chinese characters.</summary>
    [RealStepFact]
    [InlineData(@"etc\로봇\MG400\MG400-可外发3D模型-20240726.stp")]
    public async Task Step_MG400Assembly_MatchesPublishedBase(string file)
    {
        var found = await Library().InspectAsync(Sample(file));

        Assert.Equal(UpAxis.PlusZ, found.SuggestedUp);
        Assert.Contains("CREO", found.OriginatingSystem);
        Assert.Equal(190, found.Bounds.SizeY, 0);
        Assert.Equal(0, found.Bounds.MinZ, 0);
        Assert.InRange(found.Bounds.SizeZ, 440, 470);
    }

    [RealCadFact]
    [InlineData(@"etc\로봇\M1013\M1013.SLDASM")]
    [InlineData(@"etc\로봇\M1013\M1013 1.SLDPRT")]
    public async Task SolidWorksNative_GivesExportInstructions(string file)
    {
        var ex = await Assert.ThrowsAsync<CadFormatException>(() => Library().InspectAsync(Sample(file)));

        Assert.Contains("STEP", ex.Message);
    }

    /// <summary>The same geometry declared in four units must come out the same size from the real kernel.</summary>
    [RealStepFact]
    [InlineData("box-mm.step")]
    [InlineData("box-cm.step")]
    [InlineData("box-m.step")]
    [InlineData("box-in.step")]
    [InlineData("box-mm.iges")]
    public async Task Kernel_ConvertsEveryDeclaredUnitToMillimeters(string file)
    {
        var found = await Library().InspectAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", file));

        var size = CadTransform.RealSize(found.Bounds, found.SuggestedMillimetersPerUnit, UpAxis.PlusZ);

        Assert.Equal(100, size.WidthMm, 3);
        Assert.Equal(200, size.DepthMm, 3);
        Assert.Equal(50, size.HeightMm, 3);
    }
}
