using System.Windows;
using System.Windows.Media.Media3D;
using VirtualVision.Abstractions;
using VirtualVision.ViewModels;
using VirtualVision.Views;
using Xunit;

namespace VirtualVision.App.Tests;

/// <summary>The three displayed states, and the camera math the 3D view uses to drag on the floor and place name tags.</summary>
public sealed class DeviceStatusTests
{
    [Theory]
    [InlineData(DeviceHealth.Running, DeviceStatusKind.Working, "정상적으로 작동")]
    [InlineData(DeviceHealth.Alarm, DeviceStatusKind.Abnormal, "비정상 작동 (알람)")]
    [InlineData(DeviceHealth.Faulted, DeviceStatusKind.Abnormal, "비정상 작동 (모델 오류)")]
    [InlineData(DeviceHealth.Stopped, DeviceStatusKind.NotWorking, "작동안함")]
    public void Health_FoldsIntoThreeStates(DeviceHealth health, DeviceStatusKind kind, string text)
    {
        Assert.Equal(kind, DeviceStatus.From(health));
        Assert.Equal(text, DeviceStatus.Describe(health));
    }

    [Fact]
    public void States_DifferInSymbolAndColor_NotOnlyColor()
    {
        var kinds = Enum.GetValues<DeviceStatusKind>();

        Assert.Equal(kinds.Length, kinds.Select(DeviceStatus.Glyph).Distinct().Count());
        Assert.Equal(kinds.Length, kinds.Select(DeviceStatus.Label).Distinct().Count());
        Assert.Equal(kinds.Length, kinds.Select(DeviceStatus.Rgb).Distinct().Count());

        // Green, red and gray, as the operation test asks for.
        var (r, g, _) = DeviceStatus.Rgb(DeviceStatusKind.Working);
        Assert.True(g > r);
        var (r2, g2, _) = DeviceStatus.Rgb(DeviceStatusKind.Abnormal);
        Assert.True(r2 > g2);
        var (r3, g3, b3) = DeviceStatus.Rgb(DeviceStatusKind.NotWorking);
        Assert.True(Math.Max(r3, Math.Max(g3, b3)) - Math.Min(r3, Math.Min(g3, b3)) < 20);
    }

    public static TheoryData<string> Cameras => ["perspective", "orthographic"];

    [Theory]
    [MemberData(nameof(Cameras))]
    public void ProjectAndRay_AreInverses_SoADragLandsUnderTheCursor(string kind)
    {
        ProjectionCamera camera = kind == "perspective"
            ? new PerspectiveCamera(new Point3D(4, -6, 4), new Vector3D(-4, 6, -4), new Vector3D(0, 0, 1), 45)
            : new OrthographicCamera(new Point3D(4, -6, 4), new Vector3D(-4, 6, -4), new Vector3D(0, 0, 1), 8);
        var size = new Size(900, 520);

        foreach (var point in new[] { new Point3D(0, 0, 0), new Point3D(1.2, 0.4, 0), new Point3D(-0.8, 1.5, 0.7) })
        {
            var pixel = LayoutView3D.Project(camera, size, point);
            Assert.NotNull(pixel);
            var ray = LayoutView3D.RayAt(camera, size, pixel.Value);
            Assert.NotNull(ray);
            var floor = LayoutView3D.HitFloor(ray.Value, point.Z);
            Assert.NotNull(floor);
            Assert.Equal(point.X, floor.Value.X, 6);
            Assert.Equal(point.Y, floor.Value.Y, 6);
        }
    }

    [Fact]
    public void Project_CenterOfView_IsCenterOfViewport_AndBehindIsHidden()
    {
        var camera = new PerspectiveCamera(new Point3D(0, -5, 2), new Vector3D(0, 5, -2), new Vector3D(0, 0, 1), 45);
        var size = new Size(800, 600);

        var center = LayoutView3D.Project(camera, size, new Point3D(0, 0, 0));
        Assert.Equal(400, center!.Value.X, 6);
        Assert.Equal(300, center.Value.Y, 6);
        Assert.Null(LayoutView3D.Project(camera, size, new Point3D(0, -10, 4)));
    }

    [Fact]
    public void HitFloor_ParallelOrAwayRay_HasNoPoint()
    {
        Assert.Null(LayoutView3D.HitFloor((new Point3D(0, 0, 1), new Vector3D(1, 0, 0)), 0));
        Assert.Null(LayoutView3D.HitFloor((new Point3D(0, 0, 1), new Vector3D(0, 0, 1)), 0));
        Assert.Equal(new Point3D(2, 0, 0), LayoutView3D.HitFloor((new Point3D(0, 0, 2), new Vector3D(1, 0, -1)), 0));
    }
}
