using System.Windows.Media;
using System.Windows.Media.Media3D;
using HelixToolkit;
using HelixToolkit.Geometry;
using HelixToolkit.Wpf;
using Vector3 = System.Numerics.Vector3;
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
            builder.AddBox(new Vector3(0, 0.35f, 0), 0.3f, 0.28f, 0.22f);
            builder.AddCylinder(new Vector3(0, 0.35f, 0.11f), new Vector3(0, 0.35f, 0.28f), 0.14f, 24);
            var group = new Model3DGroup();
            group.Children.Add(new GeometryModel3D(builder.ToMesh().ToWndMeshGeometry3D(), MaterialHelper.CreateMaterial(Color.FromRgb(0x45, 0x5A, 0x64))));
            return group;
        }

        private static Model3D BuildRobot()
        {
            var baseBuilder = new MeshBuilder(true, true);
            baseBuilder.AddBox(new Vector3(0, 0.05f, 0), 0.4f, 0.1f, 0.4f);
            baseBuilder.AddCylinder(new Vector3(0, 0.1f, 0), new Vector3(0, 0.55f, 0), 0.12f, 20);

            var armBuilder = new MeshBuilder(true, true);
            armBuilder.AddBox(new Vector3(0.28f, 0.55f, 0), 0.55f, 0.12f, 0.12f);
            armBuilder.AddSphere(new Vector3(0.55f, 0.55f, 0), 0.09f, 20, 10);

            var group = new Model3DGroup();
            group.Children.Add(new GeometryModel3D(baseBuilder.ToMesh().ToWndMeshGeometry3D(), MaterialHelper.CreateMaterial(Color.FromRgb(0x37, 0x47, 0x4F))));
            group.Children.Add(new GeometryModel3D(armBuilder.ToMesh().ToWndMeshGeometry3D(), MaterialHelper.CreateMaterial(Color.FromRgb(0xFB, 0x8C, 0x00))));
            return group;
        }

        private static Model3D BuildConveyor()
        {
            var beltBuilder = new MeshBuilder(true, true);
            beltBuilder.AddBox(new Vector3(0, 0.2f, 0), 1.6f, 0.12f, 0.5f);

            var rollerBuilder = new MeshBuilder(true, true);
            for (var i = 0; i < 5; i++)
            {
                var x = -0.64f + i * 0.32f;
                rollerBuilder.AddCylinder(new Vector3(x, 0.27f, -0.25f), new Vector3(x, 0.27f, 0.25f), 0.06f, 16);
            }

            var group = new Model3DGroup();
            group.Children.Add(new GeometryModel3D(beltBuilder.ToMesh().ToWndMeshGeometry3D(), MaterialHelper.CreateMaterial(Color.FromRgb(0x60, 0x7D, 0x8B))));
            group.Children.Add(new GeometryModel3D(rollerBuilder.ToMesh().ToWndMeshGeometry3D(), MaterialHelper.CreateMaterial(Color.FromRgb(0x21, 0x21, 0x21))));
            return group;
        }

        private static Model3D BuildFallback()
        {
            var builder = new MeshBuilder(true, true);
            builder.AddBox(new Vector3(0, 0.25f, 0), 0.4f, 0.5f, 0.4f);
            return new GeometryModel3D(builder.ToMesh().ToWndMeshGeometry3D(), MaterialHelper.CreateMaterial(Colors.Gray));
        }
    }
}
