
using System.Windows.Media;
using System.Windows.Media.Media3D;
using HelixToolkit;
using HelixToolkit.Geometry;
using HelixToolkit.Wpf;
using VirtualVision.Abstractions;
using VirtualVision.Application.Cad;
using Vector3 = System.Numerics.Vector3;

namespace VirtualVision.Scene3D;

/// <summary>
/// Builds what the 3D view shows for a device. The scene uses meters, Z up, with each model's origin at the center of its
/// base, so a pose maps straight onto the plant floor. Sizes always come from real dimensions.
/// </summary>
public static class PrimitiveModelFactory
{
    private const float MetersPerMillimeter = 0.001f;

    /// <summary>Builds a simple shape of the device's real size.</summary>
    /// <param name="category">The device category, which picks the shape.</param>
    /// <param name="size">The real size.</param>
    /// <returns>The model.</returns>
    public static Model3D Build(DeviceCategory category, Dimensions3D size)
    {
        var w = (float)size.WidthMm * MetersPerMillimeter;
        var d = (float)size.DepthMm * MetersPerMillimeter;
        var h = (float)size.HeightMm * MetersPerMillimeter;
        switch (category)
        {
            case DeviceCategory.Camera:
                return Camera(w, d, h);
            case DeviceCategory.Motion:
                return Gantry(w, d, h);
            default:
                return Box(w, d, h, ColorFor(category));
        }
    }

    /// <summary>
    /// Builds a CAD mesh at its true size. It is never rescaled to fit: a part that looks wrong here means the unit choice
    /// is wrong, and hiding that would defeat the purpose of a layout check. The result is frozen, so it can be built on
    /// a background thread and shown on the UI thread.
    /// </summary>
    /// <param name="mesh">The mesh in file units.</param>
    /// <param name="millimetersPerUnit">The size of one file unit.</param>
    /// <param name="up">Which file axis is up.</param>
    /// <param name="color">The surface color.</param>
    /// <returns>The model, in meters, with its origin at the center of its base.</returns>
    public static Model3D BuildFromMesh(CadMesh mesh, double millimetersPerUnit, UpAxis up, Color color)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        var plant = CadTransform.ToPlant(mesh, millimetersPerUnit, up);
        var vertexCount = plant.Length / 3;
        var positions = new Point3DCollection(vertexCount);
        var indices = new Int32Collection(vertexCount);
        for (var i = 0; i < vertexCount; i++)
        {
            positions.Add(new Point3D(plant[i * 3] / 1000, plant[(i * 3) + 1] / 1000, plant[(i * 3) + 2] / 1000));
            indices.Add(i);
        }

        // No shared vertices and no normals: WPF then shades each triangle flat, which reads best for machined parts.
        var geometry = new System.Windows.Media.Media3D.MeshGeometry3D { Positions = positions, TriangleIndices = indices };
        geometry.Freeze();
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var material = new DiffuseMaterial(brush);
        material.Freeze();

        // Exports do not always keep triangles facing outward, so both sides are painted.
        var model = new GeometryModel3D(geometry, material) { BackMaterial = material };
        model.Freeze();
        return model;
    }

    /// <summary>Picks the surface color of a device's CAD model.</summary>
    /// <param name="category">The device category.</param>
    /// <returns>The color.</returns>
    public static Color ModelColor(DeviceCategory category) => category switch
    {
        DeviceCategory.Camera => Color.FromRgb(0x5C, 0x4F, 0x8C),
        DeviceCategory.Motion => Color.FromRgb(0xA8, 0xAE, 0xB8),
        DeviceCategory.Other => Color.FromRgb(0x78, 0x8C, 0xA8),
        _ => ColorFor(category),
    };

    private static Color ColorFor(DeviceCategory category) => category switch
    {
        DeviceCategory.Plc => Color.FromRgb(0x54, 0x6E, 0x9A),
        DeviceCategory.DigitalIo => Color.FromRgb(0x4B, 0x8A, 0x90),
        DeviceCategory.Conveyor => Color.FromRgb(0x60, 0x7D, 0x8B),
        DeviceCategory.Robot => Color.FromRgb(0xE0, 0x8A, 0x1E),
        _ => Color.FromRgb(0x78, 0x82, 0x90),
    };

    private static GeometryModel3D Mesh(MeshBuilder builder, Color color) =>
        new(builder.ToMesh().ToWndMeshGeometry3D(), MaterialHelper.CreateMaterial(color));

    private static Model3D Box(float w, float d, float h, Color color)
    {
        var builder = new MeshBuilder(true, true);
        builder.AddBox(new Vector3(0, 0, h / 2), w, d, h);
        return Mesh(builder, color);
    }

    private static Model3D Camera(float w, float d, float h)
    {
        var body = new MeshBuilder(true, true);
        body.AddBox(new Vector3(0, 0, h * 0.65f), w, d, h * 0.7f);

        // Looks straight down, the usual mounting for inspection.
        var lens = new MeshBuilder(true, true);
        lens.AddCylinder(new Vector3(0, 0, h * 0.3f), new Vector3(0, 0, 0), Math.Min(w, d) * 0.35f, 24);

        var group = new Model3DGroup();
        group.Children.Add(Mesh(body, Color.FromRgb(0x5C, 0x4F, 0x8C)));
        group.Children.Add(Mesh(lens, Color.FromRgb(0x22, 0x22, 0x26)));
        return group;
    }

    private static Model3D Gantry(float w, float d, float h)
    {
        var post = Math.Min(w, d) * 0.1f;
        var frame = new MeshBuilder(true, true);
        frame.AddBox(new Vector3(0, 0, h - (post / 2)), w, post, post);
        frame.AddBox(new Vector3((-w / 2) + (post / 2), 0, (h - post) / 2), post, d, h - post);
        frame.AddBox(new Vector3((w / 2) - (post / 2), 0, (h - post) / 2), post, d, h - post);

        var carriage = new MeshBuilder(true, true);
        carriage.AddBox(new Vector3(0, 0, h - (post * 1.5f)), post * 2, post * 2, post);

        var group = new Model3DGroup();
        group.Children.Add(Mesh(frame, Color.FromRgb(0xA8, 0xAE, 0xB8)));
        group.Children.Add(Mesh(carriage, Color.FromRgb(0xE0, 0x8A, 0x1E)));
        return group;
    }
}
