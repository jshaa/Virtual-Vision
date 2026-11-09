using System.Windows.Input;
using System.Windows.Media.Media3D;

namespace VirtualVision.Views;

/// <summary>
/// Moving the selected devices with the arrow keys, shared by the 2D and 3D views. Keys give exact steps, so they are the
/// precise alternative to dragging, which follows the mouse and can jump far when the view is zoomed out.
/// </summary>
public static class KeyboardNudge
{
    /// <summary>The step without modifiers, in millimeters. It matches the drag grid.</summary>
    public const double CoarseMm = 50;

    /// <summary>The step with Shift, in millimeters.</summary>
    public const double FineMm = 10;

    /// <summary>The step with Ctrl, in millimeters.</summary>
    public const double FinestMm = 1;

    /// <summary>The step for the modifiers held: 50 mm, 10 mm with Shift, 1 mm with Ctrl.</summary>
    /// <param name="modifiers">The modifier keys held.</param>
    /// <returns>The step, in millimeters.</returns>
    public static double StepMm(ModifierKeys modifiers) =>
        (modifiers & ModifierKeys.Control) != 0 ? FinestMm : (modifiers & ModifierKeys.Shift) != 0 ? FineMm : CoarseMm;

    /// <summary>The direction of an arrow key on the plan, where up is +Y, as the 2D view draws it.</summary>
    /// <param name="key">The key.</param>
    /// <returns>The unit direction, or null for other keys.</returns>
    public static (int X, int Y)? PlanDirection(Key key) => key switch
    {
        Key.Left => (-1, 0),
        Key.Right => (1, 0),
        Key.Up => (0, 1),
        Key.Down => (0, -1),
        _ => null,
    };

    /// <summary>
    /// The direction of an arrow key as seen through a 3D camera: up moves away from the viewer, right moves to the
    /// screen's right. The result is the plant axis closest to that direction, so a device stays on the grid and its X
    /// and Y change one at a time, as in the properties panel.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="lookDirection">The camera's look direction.</param>
    /// <param name="upDirection">The camera's up direction.</param>
    /// <returns>The unit direction on the floor, or null for other keys.</returns>
    public static (int X, int Y)? ScreenDirection(Key key, Vector3D lookDirection, Vector3D upDirection)
    {
        if (PlanDirection(key) is not { } plan)
        {
            return null;
        }

        // Straight down, the look direction has no floor component; the camera's up then says which way is "away".
        var forward = new Vector3D(lookDirection.X, lookDirection.Y, 0);
        if (forward.Length < 1e-6 * Math.Max(1, lookDirection.Length))
        {
            forward = new Vector3D(upDirection.X, upDirection.Y, 0);
        }

        if (forward.Length < 1e-9)
        {
            return plan;
        }

        forward.Normalize();
        var right = new Vector3D(forward.Y, -forward.X, 0);
        var wanted = (plan.X * right) + (plan.Y * forward);
        return Math.Abs(wanted.X) >= Math.Abs(wanted.Y)
            ? (Math.Sign(wanted.X), 0)
            : (0, Math.Sign(wanted.Y));
    }
}
