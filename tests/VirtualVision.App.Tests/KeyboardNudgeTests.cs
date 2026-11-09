using System.Windows.Input;
using System.Windows.Media.Media3D;
using VirtualVision.Views;
using Xunit;

namespace VirtualVision.App.Tests;

/// <summary>Arrow-key moves: exact steps for precise placement, and in 3D directions that follow the screen.</summary>
public sealed class KeyboardNudgeTests
{
    private static readonly Vector3D ZUp = new(0, 0, 1);

    [Theory]
    [InlineData(ModifierKeys.None, 50)]
    [InlineData(ModifierKeys.Shift, 10)]
    [InlineData(ModifierKeys.Control, 1)]
    [InlineData(ModifierKeys.Control | ModifierKeys.Shift, 1)]
    [InlineData(ModifierKeys.Alt, 50)]
    public void Step_DependsOnModifiers(ModifierKeys modifiers, double expected) =>
        Assert.Equal(expected, KeyboardNudge.StepMm(modifiers));

    [Fact]
    public void Plan_UpIsPlusY_AndOtherKeysDoNothing()
    {
        Assert.Equal((0, 1), KeyboardNudge.PlanDirection(Key.Up));
        Assert.Equal((-1, 0), KeyboardNudge.PlanDirection(Key.Left));
        Assert.Null(KeyboardNudge.PlanDirection(Key.R));
    }

    public static TheoryData<double, double, Key, int, int> Views => new()
    {
        // Looking along +Y (the front view): up moves away (+Y), right moves to +X.
        { 0, 1, Key.Up, 0, 1 },
        { 0, 1, Key.Right, 1, 0 },

        // Looking along -X (the side view, from +X): away is -X, the screen's right is +Y.
        { -1, 0, Key.Up, -1, 0 },
        { -1, 0, Key.Right, 0, 1 },
        { -1, 0, Key.Down, 1, 0 },

        // The default isometric camera looks along (-4, 6): mostly +Y, so up is +Y and right is +X.
        { -4, 6, Key.Up, 0, 1 },
        { -4, 6, Key.Right, 1, 0 },

        // Looking back along -Y: everything is mirrored.
        { 0.2, -1, Key.Up, 0, -1 },
        { 0.2, -1, Key.Left, 1, 0 },
    };

    [Theory]
    [MemberData(nameof(Views))]
    public void Screen_FollowsTheCamera_SnappedToAPlantAxis(double lookX, double lookY, Key key, int x, int y) =>
        Assert.Equal((x, y), KeyboardNudge.ScreenDirection(key, new Vector3D(lookX, lookY, -0.7), ZUp));

    [Fact]
    public void Screen_StraightDown_UsesTheCameraUp()
    {
        // The top view looks down with +Y at the top of the screen, so it matches the 2D plan.
        var down = new Vector3D(0, 0, -1);
        var plusY = new Vector3D(0, 1, 0);

        Assert.Equal((0, 1), KeyboardNudge.ScreenDirection(Key.Up, down, plusY));
        Assert.Equal((1, 0), KeyboardNudge.ScreenDirection(Key.Right, down, plusY));
        Assert.Null(KeyboardNudge.ScreenDirection(Key.F, down, plusY));
    }
}
