using System.Windows.Media;
using System.Windows.Media.Media3D;
using HelixToolkit.Wpf;
using VirtualVision.ViewModels;

namespace VirtualVision.Scene3D
{
    /// <summary>
    /// Builds simple recognizable placeholder geometry for the built-in object types, so the 3D scene
    /// is usable before the user ever loads a real CAD file. Units are arbitrary "meters" - sized so a
    /// handful of objects read clearly at the viewport's default camera distance.
    /// </summary>
    public static class PrimitiveModelFactory
    {
        public static Model3D Build(LayoutObjectType type)
        {
            switch (type)
            {
                case LayoutObjectType.Camera:
                    return BuildCamera();
                case LayoutObjectType.Robot:
                    return BuildRobot();
                case LayoutObjectType.Conveyor:
                    return BuildConveyor();
                default:
                    return BuildFallback();
            }
        }

        private static Model3D BuildCamera()
        {
            var builder = new MeshBuilder(true, true);
            builder.AddBox(new Point3D(0, 0.35, 0), 0.3, 0.28, 0.22);
            builder.AddCylinder(new Point3D(0, 0.35, 0.11), new Point3D(0, 0.35, 0.28), 0.14, 24);
            var group = new Model3DGroup();
            group.Children.Add(new GeometryModel3D(builder.ToMesh(), MaterialHelper.CreateMaterial(Color.FromRgb(0x45, 0x5A, 0x64))));
            return group;
        }

        private static Model3D BuildRobot()
        {
            var baseBuilder = new MeshBuilder(true, true);
            baseBuilder.AddBox(new Point3D(0, 0.05, 0), 0.4, 0.1, 0.4);
            baseBuilder.AddCylinder(new Point3D(0, 0.1, 0), new Point3D(0, 0.55, 0), 0.12, 20);

            var armBuilder = new MeshBuilder(true, true);
            armBuilder.AddBox(new Point3D(0.28, 0.55, 0), 0.55, 0.12, 0.12);
            armBuilder.AddSphere(new Point3D(0.55, 0.55, 0), 0.09, 20, 10);

            var group = new Model3DGroup();
            group.Children.Add(new GeometryModel3D(baseBuilder.ToMesh(), MaterialHelper.CreateMaterial(Color.FromRgb(0x37, 0x47, 0x4F))));
            group.Children.Add(new GeometryModel3D(armBuilder.ToMesh(), MaterialHelper.CreateMaterial(Color.FromRgb(0xFB, 0x8C, 0x00))));
            return group;
        }

        private static Model3D BuildConveyor()
        {
            var beltBuilder = new MeshBuilder(true, true);
            beltBuilder.AddBox(new Point3D(0, 0.2, 0), 1.6, 0.12, 0.5);

            var rollerBuilder = new MeshBuilder(true, true);
            for (var i = 0; i < 5; i++)
            {
                var x = -0.64 + i * 0.32;
                rollerBuilder.AddCylinder(new Point3D(x, 0.27, -0.25), new Point3D(x, 0.27, 0.25), 0.06, 16);
            }

            var group = new Model3DGroup();
            group.Children.Add(new GeometryModel3D(beltBuilder.ToMesh(), MaterialHelper.CreateMaterial(Color.FromRgb(0x60, 0x7D, 0x8B))));
            group.Children.Add(new GeometryModel3D(rollerBuilder.ToMesh(), MaterialHelper.CreateMaterial(Color.FromRgb(0x21, 0x21, 0x21))));
            return group;
        }

        private static Model3D BuildFallback()
        {
            var builder = new MeshBuilder(true, true);
            builder.AddBox(new Point3D(0, 0.25, 0), 0.4, 0.5, 0.4);
            return new GeometryModel3D(builder.ToMesh(), MaterialHelper.CreateMaterial(Colors.Gray));
        }
    }
}
