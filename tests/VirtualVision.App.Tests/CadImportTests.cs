using System.Text;
using VirtualVision.Abstractions;
using VirtualVision.Application.Cad;
using VirtualVision.Application.Projects;
using VirtualVision.Application.Running;
using VirtualVision.Drivers;
using VirtualVision.Infrastructure.Plugins;
using VirtualVision.Services;
using VirtualVision.ViewModels;
using Xunit;

namespace VirtualVision.App.Tests;

/// <summary>The CAD import flow, from file to layout, without a window.</summary>
public sealed class CadImportTests
{
    private sealed class Dialogs : IUserDialogs
    {
        public string? NextOpen { get; set; }

        public List<string> Errors { get; } = [];

        public Func<CadImportViewModel, bool> OnCadImport { get; set; } = _ => true;

        public string? PickFileToOpen(string title, string filter) => NextOpen;

        public string? PickFileToSave(string title, string filter, string suggestedName) => null;

        public void ShowError(string title, string message) => Errors.Add(message);

        public SaveChoice AskToSave(string projectName) => SaveChoice.Discard;

        public bool ConfirmCadImport(CadImportViewModel settings, CadLibrary library) => OnCadImport(settings);
    }

    private sealed class NoConverter : ICadConverter
    {
        public bool IsAvailable => false;

        public Task ConvertAsync(string source, string output, CancellationToken cancellationToken) => throw new InvalidOperationException();
    }

    private static (ShellViewModel Shell, Dialogs Dialogs) Create()
    {
        var registry = new DriverRegistry([new VirtualCameraDriver(), new StaticEquipmentDriver()]);
        var dialogs = new Dialogs();
        var cad = new CadLibrary(Directory.CreateTempSubdirectory("vv-cad-flow").FullName, new NoConverter());
        return (new ShellViewModel(registry, new RunController(registry), dialogs, [], cad), dialogs);
    }

    /// <summary>A box written as ASCII STL, in whatever unit the numbers happen to be.</summary>
    private static string Box(string name, double x, double y, double z)
    {
        string V(double a, double b, double c) => FormattableString.Invariant($"vertex {a} {b} {c}\n");
        var text = new StringBuilder("solid box\n");
        text.Append("facet normal 0 0 1\nouter loop\n").Append(V(0, 0, 0)).Append(V(x, 0, 0)).Append(V(x, y, z)).Append("endloop\nendfacet\n");
        text.Append("endsolid box\n");
        var path = Path.Combine(Directory.CreateTempSubdirectory("vv-cad-file").FullName, name);
        File.WriteAllText(path, text.ToString());
        return path;
    }

    private static async Task<CadImportViewModel> Settings(string path)
    {
        var library = new CadLibrary(Directory.CreateTempSubdirectory("vv-cad-lib").FullName, new NoConverter());
        return new CadImportViewModel(await library.InspectAsync(path), [], null);
    }

    /// <summary>The user's rule: one real size, whatever unit the drawing used. Each file is the same 1 m x 0.5 m x 0.25 m part.</summary>
    [Theory]
    [InlineData("mm", 1000, 500, 250)]
    [InlineData("cm", 100, 50, 25)]
    [InlineData("m", 1, 0.5, 0.25)]
    public async Task EveryUnit_LandsOnTheSameFootprint_InTheLayout(string unit, double x, double y, double z)
    {
        var (shell, dialogs) = Create();
        dialogs.NextOpen = Box($"part-{unit}.stl", x, y, z);
        dialogs.OnCadImport = settings =>
        {
            settings.SelectedUnit = settings.Units.Single(u => u.DisplayName == unit);
            return true;
        };

        await shell.ImportCadCommand.ExecuteAsync(null);

        var device = Assert.Single(shell.Devices);
        Assert.Equal(1000, device.WidthMm, 3);
        Assert.Equal(500, device.DepthMm, 3);
        Assert.Equal(250, device.HeightMm, 3);
        Assert.Contains("1000 × 500 × 250 mm", device.SizeText);
        Assert.Contains("100 × 50 × 25 cm", device.SizeText);
        Assert.Contains("1 × 0.5 × 0.25 m", device.SizeText);
        Assert.Equal("equipment.static", device.Definition.Type);
    }

    [Fact]
    public async Task Calibration_FromOneKnownMeasurement_ScalesEverySide()
    {
        // A file in an unknown unit: the height is known to be 1900 mm on site.
        var settings = await Settings(Box("unknown.stl", 41, 95, 36));
        settings.SelectedUp = settings.UpChoices.Single(c => c.Value == UpAxis.PlusY);
        settings.CalibrationSide = settings.Sides.Single(s => s.Side == 2);
        settings.CalibrationValue = "1900";

        settings.ApplyCalibrationCommand.Execute(null);

        Assert.Equal(1900, settings.RealSize.HeightMm, 6);
        Assert.Equal(820, settings.RealSize.WidthMm, 6);
        Assert.Equal(720, settings.RealSize.DepthMm, 6);
        Assert.Equal(20, settings.BuildReference().MillimetersPerUnit, 6);
        Assert.Contains("보정값", settings.SelectedUnit.DisplayName);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("-5")]
    [InlineData("0")]
    public async Task Calibration_BadValue_ExplainsAndChangesNothing(string value)
    {
        var settings = await Settings(Box("x.stl", 100, 100, 100));
        var before = settings.SelectedUnit;
        settings.CalibrationValue = value;

        settings.ApplyCalibrationCommand.Execute(null);

        Assert.NotEmpty(settings.CalibrationError);
        Assert.Same(before, settings.SelectedUnit);
    }

    [Fact]
    public async Task WrongUnit_ProducesAVisibleWarning()
    {
        // 1.9 "units" as millimeters would be a 2 mm press: the kind of mistake the warning exists for.
        var settings = await Settings(Box("x.stl", 0.8, 1.9, 0.7));
        Assert.Equal("m", settings.SelectedUnit.DisplayName);
        Assert.Empty(settings.Warning);

        settings.SelectedUnit = settings.Units.Single(u => u.DisplayName == "mm");

        Assert.NotEmpty(settings.Warning);
    }

    [Fact]
    public async Task ChoosingUpAxis_UpdatesSize_AndNotifiesPreview()
    {
        var settings = await Settings(Box("x.stl", 820, 1900, 720));
        var previews = 0;
        settings.PreviewChanged += () => previews++;
        Assert.Equal(1900, settings.RealSize.DepthMm);

        settings.SelectedUp = settings.UpChoices.Single(c => c.Value == UpAxis.PlusY);

        Assert.Equal(1900, settings.RealSize.HeightMm);
        Assert.Equal(720, settings.RealSize.DepthMm);
        Assert.Equal(1, previews);
    }

    [Fact]
    public async Task ImportedDevices_AreLaidOutSideBySide_AtRealSize()
    {
        var (shell, dialogs) = Create();
        dialogs.NextOpen = Box("press.stl", 820, 720, 1900);
        await shell.ImportCadCommand.ExecuteAsync(null);
        dialogs.NextOpen = Box("table.stl", 800, 600, 700);
        await shell.ImportCadCommand.ExecuteAsync(null);

        var press = shell.Devices[0];
        var table = shell.Devices[1];

        Assert.Equal(410, press.X);
        Assert.Equal(360, press.Y);
        Assert.Equal(410 + 410 + 300 + 400, table.X);
        Assert.Empty(shell.LayoutIssues);
        Assert.Equal("press", press.DisplayName);
    }

    [Fact]
    public async Task RealSizeOverlap_IsReported_UsingTheModelNotTheNominalBox()
    {
        var (shell, dialogs) = Create();
        dialogs.NextOpen = Box("a.stl", 5000, 200, 200);
        await shell.ImportCadCommand.ExecuteAsync(null);
        shell.AddDeviceAt("camera.virtual", 2000, 100);

        // The camera sits inside the 5 m part. With a nominal 1 m box it would have looked clear.
        Assert.Single(shell.LayoutIssues);
    }

    [Fact]
    public async Task EditModel_ChangesUnit_AndUndoRestores()
    {
        var (shell, dialogs) = Create();
        dialogs.NextOpen = Box("p.stl", 1000, 500, 250);
        await shell.ImportCadCommand.ExecuteAsync(null);
        var device = shell.Devices[0];
        dialogs.OnCadImport = settings =>
        {
            settings.SelectedUnit = settings.Units.Single(u => u.DisplayName == "cm");
            return true;
        };

        await shell.EditModelCommand.ExecuteAsync(null);
        Assert.Equal(10_000, device.WidthMm, 3);
        Assert.Equal(10, shell.Devices[0].Definition.Model!.MillimetersPerUnit);

        shell.UndoCommand.Execute(null);
        Assert.Equal(1000, shell.Devices[0].WidthMm, 3);
    }

    [Fact]
    public async Task Cancelling_LeavesTheProjectUntouched()
    {
        var (shell, dialogs) = Create();
        dialogs.NextOpen = Box("p.stl", 100, 100, 100);
        dialogs.OnCadImport = _ => false;

        await shell.ImportCadCommand.ExecuteAsync(null);

        Assert.Empty(shell.Devices);
        Assert.False(shell.Editor.IsDirty);
    }

    [Fact]
    public async Task SolidWorksNativeFile_ExplainsExport_AndAddsNothing()
    {
        var (shell, dialogs) = Create();
        var path = Path.Combine(Directory.CreateTempSubdirectory("vv-sld").FullName, "part.SLDPRT");
        File.WriteAllBytes(path, [1, 2, 3]);
        dialogs.NextOpen = path;

        await shell.ImportCadCommand.ExecuteAsync(null);

        Assert.Contains("STEP", Assert.Single(dialogs.Errors));
        Assert.Empty(shell.Devices);
        Assert.False(shell.IsCadBusy);
    }

    [Fact]
    public async Task SavedProject_KeepsRealSize_WhenTheCadFileIsGone()
    {
        var (shell, dialogs) = Create();
        var cad = Box("gone.stl", 820, 720, 1900);
        dialogs.NextOpen = cad;
        await shell.ImportCadCommand.ExecuteAsync(null);
        var file = Path.Combine(Directory.CreateTempSubdirectory("vv-proj").FullName, "line.vvproj");
        ProjectStore.Save(file, shell.Editor.Project);
        File.Delete(cad);

        var (other, _) = Create();
        Assert.True(other.OpenProjectFile(file));

        Assert.Equal(820, other.Devices[0].WidthMm);
        Assert.Equal(1900, other.Devices[0].HeightMm);
    }

    [Fact]
    public async Task Import_IsRefusedWhileRunning()
    {
        var (shell, _) = Create();
        await using (shell)
        {
            await shell.StartCommand.ExecuteAsync(null);

            Assert.False(shell.ImportCadCommand.CanExecute(null));
        }
    }
}
