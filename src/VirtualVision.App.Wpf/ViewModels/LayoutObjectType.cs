namespace VirtualVision.ViewModels
{
    /// <summary>The kinds of equipment the user can place in the 3D scene.</summary>
    public enum LayoutObjectType
    {
        Camera,
        Robot,
        Conveyor,

        /// <summary>A model loaded from a CAD/mesh file (.obj/.stl/.3ds/...) rather than a built-in primitive shape.</summary>
        Custom
    }
}
