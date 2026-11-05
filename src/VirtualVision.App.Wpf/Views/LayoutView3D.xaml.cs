using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Media3D;
using VirtualVision.Scene3D;
using VirtualVision.ViewModels;

namespace VirtualVision.Views;

/// <summary>
/// 3D view of the same layout the 2D canvas edits. Classic WPF 3D has no data binding for child visuals, so they are
/// synchronized here in code. The layout model has one definition, so the two views cannot disagree.
/// </summary>
public partial class LayoutView3D : UserControl
{
    private readonly List<ModelVisual3D> _visuals = [];
    private readonly Dictionary<string, Model3D> _meshCache = new(StringComparer.Ordinal);
    private ShellViewModel? _shell;
    private bool _framePending = true;

    /// <summary>Creates the view.</summary>
    public LayoutView3D()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        IsVisibleChanged += (_, _) => Rebuild();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_shell is not null)
        {
            _shell.LayoutChanged -= Rebuild;
            _shell.ProjectReplaced -= RequestFrame;
        }

        _shell = e.NewValue as ShellViewModel;
        if (_shell is not null)
        {
            _shell.LayoutChanged += Rebuild;
            _shell.ProjectReplaced += RequestFrame;
        }

        Rebuild();
    }

    private void RequestFrame()
    {
        _framePending = true;
        Rebuild();
    }

    private void Rebuild()
    {
        // Cheap to skip while hidden, and rebuilt in full as soon as the tab is shown.
        if (!IsVisible)
        {
            return;
        }

        foreach (var visual in _visuals)
        {
            Viewport.Children.Remove(visual);
        }

        _visuals.Clear();
        if (_shell is null)
        {
            return;
        }

        foreach (var device in _shell.Devices)
        {
            var transform = new Transform3DGroup();
            transform.Children.Add(new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0, 0, 1), device.YawDeg)));
            transform.Children.Add(new TranslateTransform3D(device.X / 1000, device.Y / 1000, device.Z / 1000));
            var visual = new ModelVisual3D { Content = ModelFor(device), Transform = transform };
            _visuals.Add(visual);
            Viewport.Children.Add(visual);
        }

        FitFloor();
        if (_framePending)
        {
            _framePending = false;

            // After layout, because the viewport has no size until it has been shown once.
            _ = Dispatcher.BeginInvoke(() => Viewport.ZoomExtents(), System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    /// <summary>Keeps the floor grid just larger than the layout, so that framing the scene frames the devices.</summary>
    private void FitFloor()
    {
        var devices = _shell!.Devices;
        if (devices.Count == 0)
        {
            FloorGrid.Center = new Point3D(0, 0, 0);
            FloorGrid.Width = FloorGrid.Length = 6;
            return;
        }

        const double MarginM = 1;
        var minX = devices.Min(d => d.X - (Math.Max(d.WidthMm, d.DepthMm) / 2)) / 1000;
        var maxX = devices.Max(d => d.X + (Math.Max(d.WidthMm, d.DepthMm) / 2)) / 1000;
        var minY = devices.Min(d => d.Y - (Math.Max(d.WidthMm, d.DepthMm) / 2)) / 1000;
        var maxY = devices.Max(d => d.Y + (Math.Max(d.WidthMm, d.DepthMm) / 2)) / 1000;
        FloorGrid.Center = new Point3D(Math.Round((minX + maxX) / 2), Math.Round((minY + maxY) / 2), 0);
        FloorGrid.Length = Math.Ceiling(maxX - minX + (2 * MarginM));
        FloorGrid.Width = Math.Ceiling(maxY - minY + (2 * MarginM));
    }

    private Model3D ModelFor(DeviceItemViewModel device)
    {
        var size = new Abstractions.Dimensions3D(device.WidthMm, device.DepthMm, device.HeightMm);
        if (device.Definition.Model is not { } reference)
        {
            return PrimitiveModelFactory.Build(device.Category, size);
        }

        var key = $"{reference.Path}|{reference.MillimetersPerUnit}";
        if (_meshCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        try
        {
            var mesh = PrimitiveModelFactory.LoadMesh(reference.Path, reference.MillimetersPerUnit);
            mesh.Freeze();
            _meshCache[key] = mesh;
            return mesh;
        }
        catch (InvalidOperationException ex)
        {
            _shell?.ReportModelFailure(device.Id, ex.Message);
            return PrimitiveModelFactory.Build(device.Category, size);
        }
    }
}
