using System.Globalization;
using System.Text;
using VirtualVision.Abstractions;
using VirtualVision.Application.Cad;
using VirtualVision.Application.Projects;
using Xunit;

namespace VirtualVision.Application.Tests;

public sealed class CadTests
{
    private static string TempDirectory() => Directory.CreateTempSubdirectory("vv-cad").FullName;

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    /// <summary>Writes a box as a binary STL, in whatever unit the coordinates are given.</summary>
    private static string WriteBinaryBoxStl(string directory, string name, float x, float y, float z, string header = "test")
    {
        var path = Path.Combine(directory, name);
        var triangles = new List<float[]>();
        void Quad(float[] a, float[] b, float[] c, float[] d)
        {
            triangles.Add([.. a, .. b, .. c]);
            triangles.Add([.. a, .. c, .. d]);
        }

        float[] P(float px, float py, float pz) => [px, py, pz];
        Quad(P(0, 0, 0), P(x, 0, 0), P(x, y, 0), P(0, y, 0));
        Quad(P(0, 0, z), P(x, 0, z), P(x, y, z), P(0, y, z));
        Quad(P(0, 0, 0), P(x, 0, 0), P(x, 0, z), P(0, 0, z));
        Quad(P(0, y, 0), P(x, y, 0), P(x, y, z), P(0, y, z));
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write(Encoding.ASCII.GetBytes(header.PadRight(80)));
        writer.Write((uint)triangles.Count);
        foreach (var triangle in triangles)
        {
            for (var i = 0; i < 3; i++)
            {
                writer.Write(0f);
            }

            foreach (var value in triangle)
            {
                writer.Write(value);
            }

            writer.Write((ushort)0);
        }

        return path;
    }

    /// <summary>The user's rule: 1000 mm = 100 cm = 1 m. The same real box drawn in any unit must land at the same size.</summary>
    [Theory]
    [InlineData(1000f, 500f, 250f, 1)]
    [InlineData(100f, 50f, 25f, 10)]
    [InlineData(1f, 0.5f, 0.25f, 1000)]
    [InlineData(39.37008f, 19.68504f, 9.84252f, 25.4)]
    public void SameRealBox_InAnyUnit_HasTheSameRealSize(float x, float y, float z, double millimetersPerUnit)
    {
        var path = WriteBinaryBoxStl(TempDirectory(), "box.stl", x, y, z);

        var size = CadTransform.RealSize(StlReader.Read(path).Bounds, millimetersPerUnit, UpAxis.PlusZ);

        Assert.Equal(1000, size.WidthMm, 2);
        Assert.Equal(500, size.DepthMm, 2);
        Assert.Equal(250, size.HeightMm, 2);
    }

    [Fact]
    public void DescribeSize_ShowsTheSameSizeInEveryUnit()
    {
        var text = LengthUnits.DescribeSize(new Dimensions3D(1000, 500, 250));

        Assert.Contains("1000 × 500 × 250 mm", text);
        Assert.Contains("100 × 50 × 25 cm", text);
        Assert.Contains("1 × 0.5 × 0.25 m", text);
    }

    [Theory]
    [InlineData(UpAxis.PlusZ, 820, 1900, 720)]
    [InlineData(UpAxis.PlusY, 820, 720, 1900)]
    [InlineData(UpAxis.PlusX, 1900, 720, 820)]
    [InlineData(UpAxis.MinusZ, 820, 1900, 720)]
    [InlineData(UpAxis.MinusY, 820, 720, 1900)]
    [InlineData(UpAxis.MinusX, 1900, 720, 820)]
    public void UpAxis_DecidesWhichSideIsHeight(UpAxis up, double width, double depth, double height)
    {
        var size = CadTransform.RealSize(new CadBounds(0, 0, -720, 820, 1900, 0), 1, up);

        Assert.Equal(width, size.WidthMm);
        Assert.Equal(depth, size.DepthMm);
        Assert.Equal(height, size.HeightMm);
    }

    [Theory]
    [InlineData(UpAxis.PlusZ)]
    [InlineData(UpAxis.PlusY)]
    [InlineData(UpAxis.PlusX)]
    [InlineData(UpAxis.MinusZ)]
    [InlineData(UpAxis.MinusY)]
    [InlineData(UpAxis.MinusX)]
    public void UpAxis_IsAProperRotation_SoModelsAreNeverMirrored(UpAxis up)
    {
        var (ax, ay, az) = CadTransform.Rotate(up, 1, 0, 0);
        var (bx, by, bz) = CadTransform.Rotate(up, 0, 1, 0);
        var (cx, cy, cz) = CadTransform.Rotate(up, 0, 0, 1);

        var determinant = (ax * ((by * cz) - (bz * cy))) - (ay * ((bx * cz) - (bz * cx))) + (az * ((bx * cy) - (by * cx)));

        Assert.Equal(1, determinant);
    }

    [Theory]
    [InlineData(UpAxis.PlusZ, 0, 0, 1)]
    [InlineData(UpAxis.PlusY, 0, 1, 0)]
    [InlineData(UpAxis.PlusX, 1, 0, 0)]
    [InlineData(UpAxis.MinusZ, 0, 0, -1)]
    [InlineData(UpAxis.MinusY, 0, -1, 0)]
    [InlineData(UpAxis.MinusX, -1, 0, 0)]
    public void UpAxis_SendsTheNamedAxisUp(UpAxis up, double x, double y, double z)
    {
        Assert.Equal((0.0, 0.0, 1.0), CadTransform.Rotate(up, x, y, z));
    }

    [Fact]
    public void ToPlant_ScalesAndPlacesOriginAtCenterOfBase()
    {
        // Authored in meters, Y up, away from the origin: the press pattern in another unit.
        var path = WriteBinaryBoxStl(TempDirectory(), "offset.stl", 0.8f, 1.9f, 0.7f);
        var mesh = StlReader.Read(path);

        var plant = CadTransform.ToPlant(mesh, 1000, UpAxis.PlusY);

        var xs = plant.Where((_, i) => i % 3 == 0).ToArray();
        var ys = plant.Where((_, i) => i % 3 == 1).ToArray();
        var zs = plant.Where((_, i) => i % 3 == 2).ToArray();
        Assert.Equal(-400, xs.Min(), 2);
        Assert.Equal(400, xs.Max(), 2);
        Assert.Equal(-350, ys.Min(), 2);
        Assert.Equal(350, ys.Max(), 2);
        Assert.Equal(0, zs.Min(), 2);
        Assert.Equal(1900, zs.Max(), 2);
    }

    [Fact]
    public void Stl_BinaryStartingWithSolid_IsNotMistakenForAscii()
    {
        var path = WriteBinaryBoxStl(TempDirectory(), "solid.stl", 10, 20, 30, header: "solid fake ascii header");

        var mesh = StlReader.Read(path);

        Assert.Equal(8, mesh.TriangleCount);
        Assert.Equal(20, mesh.Bounds.SizeY);
    }

    [Fact]
    public void Stl_Ascii_IsRead_RegardlessOfSystemCulture()
    {
        var path = Path.Combine(TempDirectory(), "a.stl");
        File.WriteAllText(path, """
            solid part
              facet normal 0 0 1
                outer loop
                  vertex 0.5 0 0
                  vertex 12.5 0 0
                  vertex 0.5 1e2 3.5
                endloop
              endfacet
            endsolid part
            """);

        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            var mesh = StlReader.Read(path);

            Assert.Equal(1, mesh.TriangleCount);
            Assert.Equal(12, mesh.Bounds.SizeX);
            Assert.Equal(100, mesh.Bounds.SizeY);
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Theory]
    [InlineData("nonsense")]
    [InlineData("solid x\nvertex 1 2\nendsolid")]
    [InlineData("solid x\nvertex 1 2 3\nendsolid")]
    [InlineData("solid x\nendsolid")]
    public void Stl_Damaged_IsRejectedWithAMessage(string content)
    {
        var path = Path.Combine(TempDirectory(), "bad.stl");
        File.WriteAllText(path, content);

        Assert.Throws<CadFormatException>(() => StlReader.Read(path));
    }

    [Fact]
    public void Obj_TriangulatesFaces_WithEveryIndexForm()
    {
        var path = Path.Combine(TempDirectory(), "m.obj");
        File.WriteAllText(path, """
            # A quad using several corner forms, and a triangle with negative indices.
            v 0 0 0
            v 100 0 0
            v 100 200 0
            v 0 200 50
            vn 0 0 1
            f 1/1/1 2//1 3/2 4
            f -3 -2 -1
            """);

        var mesh = ObjReader.Read(path);

        Assert.Equal(3, mesh.TriangleCount);
        Assert.Equal(100, mesh.Bounds.SizeX);
        Assert.Equal(200, mesh.Bounds.SizeY);
        Assert.Equal(50, mesh.Bounds.SizeZ);
    }

    [Theory]
    [InlineData("box-mm.step", 1.0, "mm")]
    [InlineData("box-cm.step", 10.0, "cm")]
    [InlineData("box-m.step", 1000.0, "m")]
    [InlineData("box-in.step", 25.4, "inch")]
    public void StepHeader_ReadsTheDeclaredUnit(string file, double millimetersPerUnit, string name)
    {
        var header = StepHeader.Read(Fixture(file));

        Assert.Equal(millimetersPerUnit, header.MillimetersPerUnit);
        Assert.Equal(name, header.UnitName);
    }

    private sealed class FakeConverter(bool available = true) : ICadConverter
    {
        public int Calls { get; private set; }

        public bool IsAvailable { get; } = available;

        public Task ConvertAsync(string source, string output, CancellationToken cancellationToken)
        {
            Calls++;
            var written = WriteBinaryBoxStl(Path.GetDirectoryName(output)!, Path.GetFileName(output), 100, 200, 50);
            Assert.Equal(output, written);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Library_ConvertsOnce_ThenUsesTheCache_UntilTheFileChanges()
    {
        var directory = TempDirectory();
        var step = Path.Combine(directory, "part.step");
        File.Copy(Fixture("box-mm.step"), step);
        var converter = new FakeConverter();
        var library = new CadLibrary(Path.Combine(directory, "cache"), converter);

        await library.LoadMeshAsync(step);
        await library.LoadMeshAsync(step);
        Assert.Equal(1, converter.Calls);

        File.AppendAllText(step, "\n/* changed */\n");
        await library.LoadMeshAsync(step);
        Assert.Equal(2, converter.Calls);
    }

    [Fact]
    public async Task Library_ConverterMissing_TellsHowToInstallIt()
    {
        var library = new CadLibrary(TempDirectory(), new FakeConverter(available: false));

        var ex = await Assert.ThrowsAsync<CadFormatException>(() => library.InspectAsync(Fixture("box-mm.step")));

        Assert.Contains("vv cad setup", ex.Message);
    }

    [Theory]
    [InlineData("part.SLDPRT")]
    [InlineData("assembly.sldasm")]
    public async Task Library_SolidWorksNative_ExplainsHowToExport(string name)
    {
        var path = Path.Combine(TempDirectory(), name);
        File.WriteAllBytes(path, [0, 1, 2, 3]);
        var library = new CadLibrary(TempDirectory(), new FakeConverter());

        var ex = await Assert.ThrowsAsync<CadFormatException>(() => library.InspectAsync(path));

        Assert.Contains("STEP", ex.Message);
    }

    [Fact]
    public async Task Library_MissingFile_NamesIt()
    {
        var library = new CadLibrary(TempDirectory(), new FakeConverter());

        var ex = await Assert.ThrowsAsync<CadFormatException>(() => library.InspectAsync(@"C:\nope\missing.stl"));

        Assert.Contains("missing.stl", ex.Message);
    }

    [Fact]
    public async Task Inspect_UnitlessStl_SuggestsMeters_OnlyForTinyNumbers()
    {
        var directory = TempDirectory();
        var library = new CadLibrary(TempDirectory(), new FakeConverter());

        var meters = await library.InspectAsync(WriteBinaryBoxStl(directory, "m.stl", 1, 0.5f, 0.25f));
        var millimeters = await library.InspectAsync(WriteBinaryBoxStl(directory, "mm.stl", 1000, 500, 250));

        Assert.Equal(1000, meters.SuggestedMillimetersPerUnit);
        Assert.False(meters.DeclaresUnit);
        Assert.Equal(1, millimeters.SuggestedMillimetersPerUnit);
    }

    [Fact]
    public async Task Inspect_SolidWorksPattern_SuggestsYUp()
    {
        var directory = TempDirectory();
        var library = new CadLibrary(TempDirectory(), new FakeConverter());
        var path = Path.Combine(directory, "sw.stl");
        WriteBinaryBoxStl(directory, "sw.stl", 820, 1900, -720, header: "solid press");

        var found = await library.InspectAsync(path);

        Assert.Equal(UpAxis.PlusY, found.SuggestedUp);
    }

    [Theory]
    [InlineData(2, 1, 1, true)]
    [InlineData(100000, 1, 1, true)]
    [InlineData(820, 720, 1900, false)]
    [InlineData(50, 40, 30, false)]
    public void Plausibility_FlagsLikelyWrongUnits(double w, double d, double h, bool warns)
    {
        Assert.Equal(warns, CadLibrary.PlausibilityWarning(new Dimensions3D(w, d, h)) is not null);
    }

    [Fact]
    public void Footprint_UsesTheModelsRealSize_OverTheTypesNominalSize()
    {
        var nominal = new Dimensions3D(1000, 1000, 1000);
        var device = new DeviceDefinition();
        Assert.Equal(nominal, device.RealSize(nominal));

        device.Model = new ModelReference { WidthMm = 820, DepthMm = 720, HeightMm = 1900 };

        Assert.Equal(new Dimensions3D(820, 720, 1900), device.RealSize(nominal));
    }

    [Fact]
    public void Project_StoresModelsRelatively_AndRestoresThem()
    {
        var directory = TempDirectory();
        var cad = Path.Combine(directory, "cad", "press.stl");
        Directory.CreateDirectory(Path.GetDirectoryName(cad)!);
        File.WriteAllText(cad, "x");
        var project = new ProjectDefinition
        {
            Devices =
            [
                new DeviceDefinition
                {
                    Id = "p",
                    Type = "equipment.static",
                    Model = new ModelReference { Path = cad, MillimetersPerUnit = 25.4, Up = UpAxis.PlusY, WidthMm = 820, DepthMm = 720, HeightMm = 1900 },
                },
            ],
        };
        var file = Path.Combine(directory, "line.vvproj");

        ProjectStore.Save(file, project);

        Assert.Equal(cad, project.Devices[0].Model!.Path);
        Assert.Contains("cad", File.ReadAllText(file));
        Assert.DoesNotContain(directory.Replace("\\", "\\\\", StringComparison.Ordinal), File.ReadAllText(file));

        var loaded = ProjectStore.Load(file).Devices[0].Model!;
        Assert.False(Path.IsPathRooted(loaded.Path));
        Assert.Equal(cad, ProjectStore.ResolveModelPath(loaded.Path, file));
        Assert.Equal(25.4, loaded.MillimetersPerUnit);
        Assert.Equal(UpAxis.PlusY, loaded.Up);
        Assert.Equal(new Dimensions3D(820, 720, 1900), loaded.RealSize);
    }

    [Fact]
    public void Editor_AddWithModel_UndoesAsOneStep_AndValidatorSeesRealFootprint()
    {
        var editor = new ProjectEditor(new ProjectDefinition());
        var type = new DeviceTypeDescriptor("equipment.static", "일반 장비", DeviceCategory.Other, new Dimensions3D(1000, 1000, 1000), []);
        var press = editor.AddDeviceWithModel(type, new ModelReference { WidthMm = 820, DepthMm = 720, HeightMm = 1900 }, "프레스", 0, 0);
        var table = editor.AddDeviceWithModel(type, new ModelReference { WidthMm = 800, DepthMm = 600, HeightMm = 700 }, "테이블", 700, 0);
        Dimensions3D? Footprint(DeviceDefinition d) => d.RealSize(type.Footprint);

        // The centers are 700 mm apart. Half widths 410 + 400 = 810: they overlap at real size.
        Assert.Single(LayoutValidator.Validate(editor.Project, Footprint));

        // At 900 mm they clear at real size, although nominal 1000 mm boxes would still appear to collide.
        editor.SetPoses(new Dictionary<string, Pose> { [table.Id] = new() { X = 900 } });
        Assert.Empty(LayoutValidator.Validate(editor.Project, Footprint));

        Assert.Equal("equipment1", press.Id);
        editor.Undo();
        editor.Undo();
        Assert.Single(editor.Project.Devices);
    }
}
