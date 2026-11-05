using System;
using System.Windows.Media.Media3D;
using CommunityToolkit.Mvvm.ComponentModel;
using VirtualVision.Scene3D;

namespace VirtualVision.ViewModels
{
    /// <summary>
    /// One placed object in the 3D scene: a position/rotation plus the Model3D to render (a built-in
    /// primitive shape, or a mesh imported from a CAD/mesh file). Position is world space, Y-up,
    /// matching HelixToolkit's default camera convention.
    ///
    /// CAD exports commonly use millimeters (a 200mm camera body has vertices spanning ~200 units in
    /// its own file), while this scene's built-in primitives and grid are sized assuming roughly
    /// 1 unit = 1 meter. Without correction, an imported part can be 100x+ larger than everything else
    /// and swallow the camera. LocalCenterOffset + Scale correct for this once, at load time, so every
    /// object - built-in or imported - ends up in the same visual scale and the X/Y/Z sliders stay
    /// meaningful regardless of what units the source file used.
    /// </summary>
    public sealed class LayoutObjectViewModel : ObservableObject
    {
        /// <summary>Target size (scene units) for an imported model's largest bounding-box dimension.</summary>
        private const double ImportedModelTargetSize = 1.2;

        private double _x;
        private double _y;
        private double _z;
        private double _rotationY;
        private string _label;

        public Guid Id { get; private set; }
        public LayoutObjectType Type { get; private set; }
        public Model3D Geometry { get; private set; }
        public string SourceFilePath { get; private set; }

        /// <summary>Uniform scale applied around the model's own (recentered) origin before rotation/placement.</summary>
        public double Scale { get; private set; }

        /// <summary>The raw geometry's bounding-box center, in its own file units - subtracted before scaling so X/Y/Z always mean "world position of the object's center."</summary>
        public Vector3D LocalCenterOffset { get; private set; }

        public double X
        {
            get { return _x; }
            set { SetProperty(ref _x, value); }
        }

        public double Y
        {
            get { return _y; }
            set { SetProperty(ref _y, value); }
        }

        public double Z
        {
            get { return _z; }
            set { SetProperty(ref _z, value); }
        }

        /// <summary>Yaw, in degrees, about the vertical (Y) axis.</summary>
        public double RotationY
        {
            get { return _rotationY; }
            set { SetProperty(ref _rotationY, value); }
        }

        public string Label
        {
            get { return _label; }
            set { SetProperty(ref _label, value); }
        }

        private LayoutObjectViewModel(LayoutObjectType type, string label, Model3D geometry, string sourceFilePath, double scale, Vector3D localCenterOffset)
        {
            Id = Guid.NewGuid();
            Type = type;
            _label = label;
            Geometry = geometry;
            SourceFilePath = sourceFilePath;
            Scale = scale;
            LocalCenterOffset = localCenterOffset;
        }

        public static LayoutObjectViewModel CreatePrimitive(LayoutObjectType type, string label)
        {
            return new LayoutObjectViewModel(type, label, PrimitiveModelFactory.Build(type), null, 1.0, new Vector3D(0, 0, 0));
        }

        public static LayoutObjectViewModel CreateFromModel(string label, Model3D geometry, string sourceFilePath)
        {
            var bounds = geometry.Bounds;
            var center = new Vector3D(
                bounds.X + bounds.SizeX / 2.0,
                bounds.Y + bounds.SizeY / 2.0,
                bounds.Z + bounds.SizeZ / 2.0);

            var maxDimension = Math.Max(bounds.SizeX, Math.Max(bounds.SizeY, bounds.SizeZ));
            var scale = maxDimension > 0.0001 ? ImportedModelTargetSize / maxDimension : 1.0;

            return new LayoutObjectViewModel(LayoutObjectType.Custom, label, geometry, sourceFilePath, scale, center);
        }
    }
}
