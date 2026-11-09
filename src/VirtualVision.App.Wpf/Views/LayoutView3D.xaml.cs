using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using HelixToolkit.Wpf;
using VirtualVision.Scene3D;
using VirtualVision.ViewModels;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.Views;

/// <summary>
/// 3D view of the same layout the 2D canvas edits. Classic WPF 3D has no data binding for child visuals, so they are
/// synchronized here in code. The layout model has one definition, so the two views cannot disagree.
/// </summary>
/// <remarks>
/// The left mouse button selects and drags devices across the floor; every move goes through the shell, so it is one
/// undoable step and is saved with the project like a move in the 2D view. The right and middle buttons and the wheel
/// stay with Helix for the camera. While a run is active each device is painted in its operation-test state color.
/// </remarks>
public partial class LayoutView3D : UserControl
{
    private const double SnapMm = 50;
    private const double DragThresholdPx = 3;
    private static readonly Color SelectionColor = Color.FromRgb(33, 118, 214);
    private static readonly Brush LabelBackground = Frozen(new SolidColorBrush(Color.FromArgb(0xEE, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush LabelBorder = Frozen(new SolidColorBrush(Color.FromRgb(0xC9, 0xCF, 0xD7)));
    private static readonly Brush LabelText = Frozen(new SolidColorBrush(Color.FromRgb(45, 52, 62)));

    private readonly List<DevicePresentation> _presentations = [];

    // Kept between rebuilds, so a selection or status change does not send every model, including large CAD meshes, to
    // the render thread again. A device's visual is replaced only when its model itself changes.
    private readonly Dictionary<string, DeviceVisual> _deviceVisuals = new(StringComparer.Ordinal);
    private readonly Dictionary<(Abstractions.DeviceCategory, double, double, double), Model3D> _primitiveCache = [];
    private readonly Dictionary<(Model3D, DeviceStatusKind), Model3D> _tintCache = new(new ModelStatusComparer());
    private readonly Dictionary<string, Model3D> _meshCache = new(StringComparer.Ordinal);
    private readonly HashSet<string> _loading = new(StringComparer.Ordinal);
    private ShellViewModel? _shell;
    private bool _framePending = true;

    // Dragging devices across the floor.
    private DeviceItemViewModel? _pressedDevice;
    private Point _pressPoint;
    private Point3D _dragStartFloor;
    private bool _dragging;
    private Vector _dragOffsetMm;

    /// <summary>Creates the view.</summary>
    public LayoutView3D()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        IsVisibleChanged += (_, _) => Rebuild();
    }

    /// <summary>Projects a scene point to the viewport's pixels; the inverse of <see cref="RayAt"/>.</summary>
    /// <param name="camera">The camera.</param>
    /// <param name="viewportSize">The viewport's size in pixels.</param>
    /// <param name="point">The point in the scene, in meters.</param>
    /// <returns>The pixel, or null when the point is behind the camera or the camera type is not supported.</returns>
    public static Point? Project(Camera camera, Size viewportSize, Point3D point)
    {
        if (camera is not ProjectionCamera projection || viewportSize.Width <= 0 || viewportSize.Height <= 0)
        {
            return null;
        }

        var look = projection.LookDirection;
        look.Normalize();
        var right = Vector3D.CrossProduct(look, projection.UpDirection);
        right.Normalize();
        var up = Vector3D.CrossProduct(right, look);
        var aspect = viewportSize.Height / viewportSize.Width;
        var offset = point - projection.Position;
        var depth = Vector3D.DotProduct(offset, look);
        double nx;
        double ny;
        switch (projection)
        {
            case PerspectiveCamera perspective:
                if (depth <= 1e-6)
                {
                    return null;
                }

                var tan = Math.Tan(perspective.FieldOfView * Math.PI / 360);
                nx = Vector3D.DotProduct(offset, right) / (depth * tan);
                ny = Vector3D.DotProduct(offset, up) / (depth * tan * aspect);
                break;
            case OrthographicCamera orthographic:
                var half = orthographic.Width / 2;
                nx = Vector3D.DotProduct(offset, right) / half;
                ny = Vector3D.DotProduct(offset, up) / (half * aspect);
                break;
            default:
                return null;
        }

        return new Point((nx + 1) / 2 * viewportSize.Width, (1 - ny) / 2 * viewportSize.Height);
    }

    /// <summary>What was drawn for one device, so a drag can move it without rebuilding the scene.</summary>
    private sealed class DevicePresentation(DeviceItemViewModel device, ModelVisual3D body, FrameworkElement? label, Point3D labelPosition)
    {
        public DeviceItemViewModel Device { get; } = device;

        public ModelVisual3D Body { get; } = body;

        public FrameworkElement? Label { get; } = label;

        public Point3D LabelPosition { get; } = labelPosition;

        /// <summary>The drag preview's displacement, in meters.</summary>
        public Vector3D Offset { get; set; }
    }

    /// <summary>
    /// Computes the ray under a point of the viewport, for a perspective or orthographic camera. Used to find where the
    /// mouse meets the floor; WPF's own hit testing only finds surfaces, and the floor under a dragged part is empty.
    /// </summary>
    /// <param name="camera">The camera.</param>
    /// <param name="viewportSize">The viewport's size in pixels.</param>
    /// <param name="point">The point, in the viewport's pixels.</param>
    /// <returns>The ray's origin and direction, or null when the camera type is not supported.</returns>
    public static (Point3D Origin, Vector3D Direction)? RayAt(Camera camera, Size viewportSize, Point point)
    {
        if (camera is not ProjectionCamera projection || viewportSize.Width <= 0 || viewportSize.Height <= 0)
        {
            return null;
        }

        var look = projection.LookDirection;
        look.Normalize();
        var right = Vector3D.CrossProduct(look, projection.UpDirection);
        right.Normalize();
        var up = Vector3D.CrossProduct(right, look);
        var aspect = viewportSize.Height / viewportSize.Width;
        var nx = (2 * point.X / viewportSize.Width) - 1;
        var ny = 1 - (2 * point.Y / viewportSize.Height);

        switch (projection)
        {
            case PerspectiveCamera perspective:
            {
                // WPF's field of view is horizontal.
                var tan = Math.Tan(perspective.FieldOfView * Math.PI / 360);
                var direction = look + (right * nx * tan) + (up * ny * tan * aspect);
                direction.Normalize();
                return (perspective.Position, direction);
            }

            case OrthographicCamera orthographic:
            {
                var half = orthographic.Width / 2;
                var origin = orthographic.Position + (right * nx * half) + (up * ny * half * aspect);
                return (origin, look);
            }

            default:
                return null;
        }
    }

    /// <summary>Intersects a ray with the horizontal plane at a height.</summary>
    /// <param name="ray">The ray.</param>
    /// <param name="heightM">The plane's height, in meters.</param>
    /// <returns>The point, or null when the ray is parallel to the plane or points away from it.</returns>
    public static Point3D? HitFloor((Point3D Origin, Vector3D Direction) ray, double heightM)
    {
        if (Math.Abs(ray.Direction.Z) < 1e-9)
        {
            return null;
        }

        var t = (heightM - ray.Origin.Z) / ray.Direction.Z;
        return t <= 0 ? null : ray.Origin + (ray.Direction * t);
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    private static double Snap(double value, double grid) => grid > 0 ? Math.Round(value / grid) * grid : value;

    private static Transform3D PoseTransform(DeviceItemViewModel device)
    {
        var transform = new Transform3DGroup();
        transform.Children.Add(new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0, 0, 1), device.YawDeg)));
        transform.Children.Add(new TranslateTransform3D(device.X / 1000, device.Y / 1000, device.Z / 1000));
        return transform;
    }

    /// <summary>Repaints a model in one color, sharing its geometry. Used for the run-time state colors.</summary>
    private static Model3D Tint(Model3D model, Material material) => model switch
    {
        GeometryModel3D geometry => new GeometryModel3D(geometry.Geometry, material) { BackMaterial = material, Transform = geometry.Transform },
        Model3DGroup group => TintGroup(group, material),
        _ => model,
    };

    private static Model3DGroup TintGroup(Model3DGroup group, Material material)
    {
        var tinted = new Model3DGroup { Transform = group.Transform };
        foreach (var child in group.Children)
        {
            tinted.Children.Add(Tint(child, material));
        }

        return tinted;
    }

    private static Material StatusMaterial(DeviceStatusKind kind)
    {
        var (r, g, b) = DeviceStatus.Rgb(kind);
        return Frozen(new DiffuseMaterial(Frozen(new SolidColorBrush(Color.FromRgb(r, g, b)))));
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
        // A new project: start the per-device caches afresh so models of the old one are not kept alive.
        _framePending = true;
        foreach (var visual in _deviceVisuals.Values)
        {
            Viewport.Children.Remove(visual.Body);
        }

        _deviceVisuals.Clear();
        _primitiveCache.Clear();
        _tintCache.Clear();
        Rebuild();
    }

    private void Rebuild()
    {
        // Cheap to skip while hidden, and rebuilt in full as soon as the tab is shown.
        if (!IsVisible)
        {
            return;
        }

        var started = ViewTimings.Start();
        _presentations.Clear();
        LabelLayer.Children.Clear();
        if (_shell is null)
        {
            foreach (var visual in _deviceVisuals.Values)
            {
                Viewport.Children.Remove(visual.Body);
            }

            _deviceVisuals.Clear();
            return;
        }

        var running = _shell.IsRunning;
        var present = new HashSet<string>(StringComparer.Ordinal);
        foreach (var device in _shell.Devices)
        {
            present.Add(device.Id);
            var model = ModelFor(device);
            if (running)
            {
                model = Tinted(model, device.StatusKind);
            }

            var body = BodyFor(device, model);
            Select(body, device);
            var labelPosition = new Point3D(device.X / 1000, device.Y / 1000, (device.Z + device.HeightMm) / 1000);
            FrameworkElement? label = null;
            if (ShowLabels.IsChecked == true)
            {
                label = MakeLabel(device, running);
                LabelLayer.Children.Add(label);
            }

            _presentations.Add(new DevicePresentation(device, body.Body, label, labelPosition));
        }

        foreach (var gone in _deviceVisuals.Keys.Where(id => !present.Contains(id)).ToList())
        {
            Viewport.Children.Remove(_deviceVisuals[gone].Body);
            _deviceVisuals.Remove(gone);
        }

        FitFloor();
        PositionLabels();
        ViewTimings.Stop(started, "3d-rebuild", _shell.Devices.Count);
        if (_framePending)
        {
            _framePending = false;

            // After layout, because the viewport has no size until it has been shown once.
            _ = Dispatcher.BeginInvoke(() => Viewport.ZoomExtents(), System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    /// <summary>The device's body: reused while its model is the same object, rebuilt when the model changes.</summary>
    private DeviceVisual BodyFor(DeviceItemViewModel device, Model3D model)
    {
        if (!_deviceVisuals.TryGetValue(device.Id, out var visual) || !ReferenceEquals(visual.Content, model))
        {
            if (visual is not null)
            {
                Viewport.Children.Remove(visual.Body);
            }

            // The body holds the model and its selection box, so a drag can move both with one transform.
            var modelVisual = new ModelVisual3D { Content = model };
            var body = new ModelVisual3D();
            body.Children.Add(modelVisual);
            visual = new DeviceVisual(body, modelVisual, model);
            _deviceVisuals[device.Id] = visual;
            Viewport.Children.Add(body);
        }

        // Cheap: a transform change does not resend the mesh. The body's own transform is the drag preview; clear it.
        visual.ModelVisual.Transform = PoseTransform(device);
        visual.Body.Transform = Transform3D.Identity;
        return visual;
    }

    /// <summary>Shows or hides the selection box, sized and placed for the device as it is now.</summary>
    private static void Select(DeviceVisual visual, DeviceItemViewModel device)
    {
        if (!device.IsSelected)
        {
            if (visual.Box is not null)
            {
                visual.Body.Children.Remove(visual.Box);
                visual.Box = null;
            }

            return;
        }

        if (visual.Box is null)
        {
            visual.Box = new BoundingBoxWireFrameVisual3D { Color = SelectionColor, Thickness = 2 };
            visual.Body.Children.Add(visual.Box);
        }

        visual.Box.BoundingBox = new Rect3D(-device.WidthMm / 2000, -device.DepthMm / 2000, 0, device.WidthMm / 1000, device.DepthMm / 1000, device.HeightMm / 1000);
        visual.Box.Transform = PoseTransform(device);
    }

    /// <summary>The model in a status color, made once per model and status so its identity stays stable.</summary>
    private Model3D Tinted(Model3D model, DeviceStatusKind status)
    {
        if (!_tintCache.TryGetValue((model, status), out var tinted))
        {
            tinted = Tint(model, StatusMaterial(status));
            if (tinted.CanFreeze)
            {
                tinted.Freeze();
            }

            _tintCache[(model, status)] = tinted;
        }

        return tinted;
    }

    private sealed class DeviceVisual(ModelVisual3D body, ModelVisual3D modelVisual, Model3D content)
    {
        public ModelVisual3D Body { get; } = body;

        public ModelVisual3D ModelVisual { get; } = modelVisual;

        public Model3D Content { get; } = content;

        public BoundingBoxWireFrameVisual3D? Box { get; set; }
    }

    /// <summary>Compares the model by identity, not by value: two equal-looking models are still different objects.</summary>
    private sealed class ModelStatusComparer : IEqualityComparer<(Model3D Model, DeviceStatusKind Status)>
    {
        public bool Equals((Model3D Model, DeviceStatusKind Status) x, (Model3D Model, DeviceStatusKind Status) y) =>
            ReferenceEquals(x.Model, y.Model) && x.Status == y.Status;

        public int GetHashCode((Model3D Model, DeviceStatusKind Status) obj) =>
            HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.Model), obj.Status);
    }

    /// <summary>A name tag; during a run it also carries the state's symbol and word, in the state's color.</summary>
    private static Border MakeLabel(DeviceItemViewModel device, bool running)
    {
        var text = new TextBlock
        {
            Text = running ? $"{device.StatusGlyph} {device.DisplayName} · {device.StatusText}" : device.DisplayName,
            Foreground = running ? Converters.StatusToBrushConverter.For(device.StatusKind) : LabelText,
            FontSize = 12,
            FontWeight = device.IsSelected || running ? FontWeights.SemiBold : FontWeights.Normal,
        };
        var border = new Border
        {
            Child = text,
            Background = LabelBackground,
            BorderBrush = device.IsSelected ? new SolidColorBrush(SelectionColor) : LabelBorder,
            BorderThickness = new Thickness(device.IsSelected ? 1.5 : 1),
            CornerRadius = new CornerRadius(2),
            Padding = new Thickness(4, 1, 4, 1),
        };
        border.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return border;
    }

    /// <summary>Places each name tag just above its device's top, centered, wherever the camera now is.</summary>
    private void PositionLabels()
    {
        var camera = Viewport.Camera;
        var size = new Size(Viewport.Viewport.ActualWidth, Viewport.Viewport.ActualHeight);
        var placed = new List<Rect>();

        // Highest first: a robot on a table keeps its tag right above it, and the table's tag moves aside.
        foreach (var presentation in _presentations.OrderByDescending(p => p.LabelPosition.Z))
        {
            if (presentation.Label is not { } label)
            {
                continue;
            }

            if (camera is null || Project(camera, size, presentation.LabelPosition + presentation.Offset) is not { } pixel)
            {
                label.Visibility = Visibility.Collapsed;
                continue;
            }

            var box = new Rect(pixel.X - (label.DesiredSize.Width / 2), pixel.Y - label.DesiredSize.Height - 4, label.DesiredSize.Width, label.DesiredSize.Height);
            for (var tries = 0; tries < 6 && placed.Any(r => r.IntersectsWith(box)); tries++)
            {
                box.Y = placed.Where(r => r.IntersectsWith(box)).Max(r => r.Bottom) + 1;
            }

            placed.Add(box);
            label.Visibility = Visibility.Visible;
            Canvas.SetLeft(label, box.X);
            Canvas.SetTop(label, box.Y);
        }
    }

    private void Viewport_CameraChanged(object sender, RoutedEventArgs e) => PositionLabels();

    private void Viewport_SizeChanged(object sender, SizeChangedEventArgs e) => PositionLabels();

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
        GridText.Text = Loc.F("바닥 격자: 가는 선 0.5 m · 굵은 선 1 m · 바닥 {0:0} × {1:0} m", FloorGrid.Length, FloorGrid.Width);
    }

    private Model3D ModelFor(DeviceItemViewModel device)
    {
        var size = new Abstractions.Dimensions3D(device.WidthMm, device.DepthMm, device.HeightMm);
        if (device.Definition.Model is not { } reference || _shell is null)
        {
            return Primitive(device.Category, size);
        }

        var path = _shell.ResolveModelPath(reference);
        var key = string.Create(CultureInfo.InvariantCulture, $"{path}|{reference.MillimetersPerUnit}|{reference.Up}|{device.Category}");
        if (_meshCache.TryGetValue(key, out var ready))
        {
            return ready;
        }

        if (_loading.Add(key))
        {
            _ = LoadAsync(key, path, reference, device.Id, device.Category);
        }

        // Stands in at the correct size until the mesh is ready, or if the file cannot be read.
        return Primitive(Abstractions.DeviceCategory.Other, size);
    }

    /// <summary>A default shape, made once per category and size so its identity stays stable between rebuilds.</summary>
    private Model3D Primitive(Abstractions.DeviceCategory category, Abstractions.Dimensions3D size)
    {
        var key = (category, size.WidthMm, size.DepthMm, size.HeightMm);
        if (!_primitiveCache.TryGetValue(key, out var model))
        {
            model = PrimitiveModelFactory.Build(category, size);
            if (model.CanFreeze)
            {
                model.Freeze();
            }

            _primitiveCache[key] = model;
        }

        return model;
    }

    private async Task LoadAsync(string key, string path, Application.Projects.ModelReference reference, string deviceId, Abstractions.DeviceCategory category)
    {
        try
        {
            var library = _shell!.Cad;
            var color = PrimitiveModelFactory.ModelColor(category);

            // Large assemblies take seconds to read and build, and the layout must stay usable meanwhile.
            var started = ViewTimings.Start();
            var model = await Task.Run(async () =>
            {
                var mesh = await library.LoadMeshAsync(path);
                return PrimitiveModelFactory.BuildFromMesh(mesh, reference.MillimetersPerUnit, reference.Up, color);
            });
            ViewTimings.Stop(started, "cad-load", 1);
            _meshCache[key] = model;
            _shell?.ReportModelLoaded(deviceId);
            Rebuild();
        }
        catch (Application.Cad.CadFormatException ex)
        {
            _shell?.ReportModelFailure(deviceId, ex.Message);
        }
        catch (IOException ex)
        {
            _shell?.ReportModelFailure(deviceId, ex.Message);
        }
    }

    private DeviceItemViewModel? HitTestDevice(Point point)
    {
        DeviceItemViewModel? found = null;
        var bodies = _presentations.ToDictionary(p => (Visual3D)p.Body, p => p.Device);
        VisualTreeHelper.HitTest(
            Viewport.Viewport,
            null,
            result =>
            {
                // Hits arrive nearest first. The model sits one level under the body, so walk up to find whose it is.
                DependencyObject? visual = result.VisualHit;
                while (visual is Visual3D v)
                {
                    if (bodies.TryGetValue(v, out var device))
                    {
                        found = device;
                        return HitTestResultBehavior.Stop;
                    }

                    visual = VisualTreeHelper.GetParent(v);
                }

                return HitTestResultBehavior.Continue;
            },
            new PointHitTestParameters(point));
        return found;
    }

    private Point3D? FloorUnder(Point point, double heightM) =>
        Viewport.Camera is { } camera && RayAt(camera, new Size(Viewport.Viewport.ActualWidth, Viewport.Viewport.ActualHeight), point) is { } ray ? HitFloor(ray, heightM) : null;

    private void Viewport_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // The view cube and the axis indicator are viewports of their own, and keep their clicks.
        if (_shell is null || (e.OriginalSource is Viewport3D own && own != Viewport.Viewport))
        {
            return;
        }

        Viewport.Focus();
        DragText.Visibility = Visibility.Collapsed;
        var point = e.GetPosition(Viewport.Viewport);
        var hit = HitTestDevice(point);
        var additive = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        if (hit is null)
        {
            if (!additive)
            {
                _shell.SelectOnly(null);
            }

            return;
        }

        if (additive)
        {
            hit.IsSelected = !hit.IsSelected;
        }
        else if (!hit.IsSelected)
        {
            _shell.SelectOnly(hit.Id);
        }

        if (_shell.CanEditLayout && hit.IsSelected && FloorUnder(point, hit.Z / 1000) is { } floor)
        {
            _pressedDevice = hit;
            _pressPoint = point;
            _dragStartFloor = floor;
            _dragging = false;
            _dragOffsetMm = default;
            Viewport.CaptureMouse();
        }

        e.Handled = true;
    }

    private void Viewport_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_pressedDevice is null || _shell is null)
        {
            return;
        }

        var point = e.GetPosition(Viewport.Viewport);
        if (!_dragging && (point - _pressPoint).Length < DragThresholdPx)
        {
            return;
        }

        _dragging = true;
        if (FloorUnder(point, _pressedDevice.Z / 1000) is not { } floor)
        {
            return;
        }

        _dragOffsetMm = new Vector((floor.X - _dragStartFloor.X) * 1000, (floor.Y - _dragStartFloor.Y) * 1000);
        var snap = (Keyboard.Modifiers & ModifierKeys.Alt) != 0 ? 0 : SnapMm;
        foreach (var presentation in _presentations.Where(p => p.Device.IsSelected))
        {
            // The preview snaps the same way the move will, so what is shown is where the device lands.
            var device = presentation.Device;
            var dx = (Snap(device.X + _dragOffsetMm.X, snap) - device.X) / 1000;
            var dy = (Snap(device.Y + _dragOffsetMm.Y, snap) - device.Y) / 1000;
            presentation.Body.Transform = new TranslateTransform3D(dx, dy, 0);
            presentation.Offset = new Vector3D(dx, dy, 0);
        }

        PositionLabels();

        DragText.Text = Loc.F("이동 중: ΔX {0:0} mm, ΔY {1:0} mm ({2})", _dragOffsetMm.X, _dragOffsetMm.Y, snap > 0 ? Loc.T("50mm 격자") : Loc.T("격자 해제"));
        DragText.Visibility = Visibility.Visible;
        e.Handled = true;
    }

    private void Viewport_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_pressedDevice is null)
        {
            return;
        }

        var moved = _dragging && (Math.Abs(_dragOffsetMm.X) > 0.5 || Math.Abs(_dragOffsetMm.Y) > 0.5);
        var offset = _dragOffsetMm;
        _pressedDevice = null;
        _dragging = false;
        _dragOffsetMm = default;
        DragText.Visibility = Visibility.Collapsed;
        Viewport.ReleaseMouseCapture();
        if (moved)
        {
            _shell?.MoveSelected(offset.X, offset.Y, (Keyboard.Modifiers & ModifierKeys.Alt) != 0 ? 0 : SnapMm);
        }

        // A click without a move leaves the preview transforms untouched, so nothing needs undoing.
        Rebuild();
        e.Handled = true;
    }

    private void Viewport_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_shell is null)
        {
            return;
        }

        var anySelected = _shell.Devices.Any(d => d.IsSelected);
        switch (e.Key)
        {
            case Key.F:
                Viewport.ZoomExtents(300);
                break;
            case Key.Space:
                FocusSelected();
                break;
            case Key.Delete when _shell.DeleteSelectedCommand.CanExecute(null):
                _shell.DeleteSelectedCommand.Execute(null);
                break;
            case Key.R when anySelected:
                _shell.RotateSelected((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -15 : 15);
                break;

            // Without a selection the arrow keys keep turning the camera, as Helix does by default.
            // Up moves away from the viewer and right to the screen's right, whichever way the camera faces.
            case Key.Left or Key.Right or Key.Up or Key.Down when anySelected && _shell.CanEditLayout && Viewport.Camera is ProjectionCamera camera:
                var (x, y) = KeyboardNudge.ScreenDirection(e.Key, camera.LookDirection, camera.UpDirection)!.Value;
                var step = KeyboardNudge.StepMm(Keyboard.Modifiers);
                _shell.MoveSelected(x * step, y * step, 0);
                ShowNudge(x * step, y * step);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    /// <summary>Says which way and how far the last key moved the selection, since the plant axis depends on the camera.</summary>
    private void ShowNudge(double dxMm, double dyMm)
    {
        var axis = dxMm != 0 ? "X" : "Y";
        var amount = dxMm != 0 ? dxMm : dyMm;
        DragText.Text = Loc.F("방향키 이동: {0} {1:+0;-0} mm (Shift 10 mm, Ctrl 1 mm)", axis, amount);
        DragText.Visibility = Visibility.Visible;
    }

    private void FocusSelected()
    {
        var selected = _shell?.Devices.Where(d => d.IsSelected).ToList() ?? [];
        if (selected.Count == 0)
        {
            Viewport.ZoomExtents(300);
            return;
        }

        var bounds = Rect3D.Empty;
        foreach (var device in selected)
        {
            var reach = Math.Max(device.WidthMm, device.DepthMm) / 2000;
            bounds.Union(new Rect3D((device.X / 1000) - reach, (device.Y / 1000) - reach, device.Z / 1000, reach * 2, reach * 2, device.HeightMm / 1000));
        }

        Viewport.ZoomExtents(bounds, 300);
    }

    private void SetView(Vector3D lookDirection, Vector3D upDirection)
    {
        if (Viewport.Camera is ProjectionCamera camera)
        {
            camera.LookDirection = lookDirection;
            camera.UpDirection = upDirection;
        }

        Viewport.ZoomExtents(300);
    }

    private void Fit_Click(object sender, RoutedEventArgs e) => Viewport.ZoomExtents(300);

    private void FocusSelected_Click(object sender, RoutedEventArgs e) => FocusSelected();

    private void ViewTop_Click(object sender, RoutedEventArgs e) => SetView(new Vector3D(0, 0, -1), new Vector3D(0, 1, 0));

    private void ViewFront_Click(object sender, RoutedEventArgs e) => SetView(new Vector3D(0, 1, 0), new Vector3D(0, 0, 1));

    private void ViewSide_Click(object sender, RoutedEventArgs e) => SetView(new Vector3D(-1, 0, 0), new Vector3D(0, 0, 1));

    private void ViewIso_Click(object sender, RoutedEventArgs e) => SetView(new Vector3D(-4, 6, -4), new Vector3D(0, 0, 1));

    private void ShowLabels_Changed(object sender, RoutedEventArgs e) => Rebuild();
}
