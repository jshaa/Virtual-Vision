using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using VirtualVision.Abstractions;
using VirtualVision.ViewModels;

namespace VirtualVision.Views;

/// <summary>
/// The 2D line layout, drawn to real scale. All coordinates in the model are millimeters; this control only maps them
/// to the screen, so zooming never changes a dimension. Draws with OnRender instead of one element per device, because
/// the drawing and hit testing are simple and it stays fast while panning large layouts.
/// </summary>
public sealed class LayoutCanvas : FrameworkElement
{
    /// <summary>The data format used when dragging from the palette.</summary>
    public const string DeviceTypeFormat = "VirtualVision.DeviceType";

    private const double MinScale = 0.01;
    private const double MaxScale = 2.0;
    private const double RulerSize = 22;
    private const double SnapMm = 50;
    private const double RotateSnapDeg = 15;
    private const double HandleGap = 22;
    private const double HandleRadius = 6;

    private static readonly Pen GridMinorPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(32, 110, 120, 135)), 1));
    private static readonly Pen GridMajorPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(70, 110, 120, 135)), 1));
    private static readonly Pen OutlinePen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(70, 80, 95)), 1));
    private static readonly Pen SelectedPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(33, 118, 214)), 2.5));
    private static readonly Pen IssuePen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(214, 69, 65)), 2) { DashStyle = DashStyles.Dash });
    private static readonly Pen BandPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(33, 118, 214)), 1) { DashStyle = DashStyles.Dash });
    private static readonly Brush BandFill = Frozen(new SolidColorBrush(Color.FromArgb(30, 33, 118, 214)));
    private static readonly Brush CanvasBrush = Frozen(new SolidColorBrush(Color.FromRgb(250, 251, 252)));
    private static readonly Brush RulerBrush = Frozen(new SolidColorBrush(Color.FromRgb(238, 240, 243)));
    private static readonly Brush TextBrush = Frozen(new SolidColorBrush(Color.FromRgb(45, 52, 62)));
    private static readonly Brush MutedBrush = Frozen(new SolidColorBrush(Color.FromRgb(105, 115, 130)));
    private static readonly Pen WhitePen = Frozen(new Pen(Brushes.White, 1.5));
    private static readonly Pen RulerPen =Frozen(new Pen(new SolidColorBrush(Color.FromRgb(150, 158, 170)), 1));
    private static readonly Typeface LabelFace = new("Malgun Gothic");

    private ShellViewModel? _shell;
    private double _scale = 0.2;
    private Vector _origin = new(120, 500);
    private Point _pressPoint;
    private Point _lastPoint;
    private DragKind _drag = DragKind.None;
    private Vector _dragOffset;
    private double _previewYaw;
    private readonly List<Rect> _labelRects = [];
    private bool _fitPending = true;

    /// <summary>Creates the canvas.</summary>
    public LayoutCanvas()
    {
        Focusable = true;
        AllowDrop = true;
        ClipToBounds = true;
        DataContextChanged += OnDataContextChanged;
        SizeChanged += (_, _) =>
        {
            if (_fitPending && ActualWidth > 0)
            {
                FitToView();
            }
        };
    }

    private enum DragKind
    {
        None,
        Move,
        Band,
        Pan,
        Rotate,
    }

    /// <summary>Scales and centers the view so every device is visible.</summary>
    public void FitToView()
    {
        if (ActualWidth <= 0 || ActualHeight <= 0)
        {
            _fitPending = true;
            return;
        }

        _fitPending = false;
        var devices = _shell?.Devices;
        if (devices is null || devices.Count == 0)
        {
            _scale = 0.2;
            _origin = new Vector(RulerSize + 80, ActualHeight - RulerSize - 80);
            InvalidateVisual();
            return;
        }

        var minX = devices.Min(d => d.X - Reach(d));
        var maxX = devices.Max(d => d.X + Reach(d));
        var minY = devices.Min(d => d.Y - Reach(d));
        var maxY = devices.Max(d => d.Y + Reach(d));
        const double Margin = 60;
        var width = Math.Max(1, ActualWidth - RulerSize - (2 * Margin));
        var height = Math.Max(1, ActualHeight - RulerSize - (2 * Margin));
        _scale = Math.Clamp(Math.Min(width / Math.Max(1, maxX - minX), height / Math.Max(1, maxY - minY)), MinScale, MaxScale);
        var centerX = (minX + maxX) / 2;
        var centerY = (minY + maxY) / 2;
        _origin = new Vector(
            RulerSize + ((ActualWidth - RulerSize) / 2) - (centerX * _scale),
            RulerSize + ((ActualHeight - RulerSize) / 2) + (centerY * _scale));
        InvalidateVisual();
    }

    /// <inheritdoc />
    protected override void OnRender(DrawingContext dc)
    {
        ArgumentNullException.ThrowIfNull(dc);
        var started = ViewTimings.Start();
        var bounds = new Rect(0, 0, ActualWidth, ActualHeight);
        dc.DrawRectangle(CanvasBrush, null, bounds);
        DrawGrid(dc);
        if (_shell is not null)
        {
            // Bodies first, lowest first, so a robot on a table is drawn over it; then every label, so none is covered.
            var ordered = DrawOrder();
            foreach (var device in ordered)
            {
                DrawBody(dc, device);
            }

            _labelRects.Clear();
            foreach (var device in ordered)
            {
                DrawLabels(dc, device);
            }
        }

        if (_drag == DragKind.Band)
        {
            dc.DrawRectangle(BandFill, BandPen, new Rect(_pressPoint, _lastPoint));
        }

        DrawRulers(dc);
        DrawScaleBar(dc);
        ViewTimings.Stop(started, "2d-draw", _shell?.Devices.Count ?? 0);
    }

    /// <inheritdoc />
    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnMouseDown(e);
        Focus();
        var point = e.GetPosition(this);
        _pressPoint = point;
        _lastPoint = point;

        if (e.ChangedButton is MouseButton.Middle or MouseButton.Right)
        {
            _drag = DragKind.Pan;
            CaptureMouse();
            return;
        }

        if (e.ChangedButton != MouseButton.Left || _shell is null)
        {
            return;
        }

        if (RotationHandleTarget() is { } turning && (point - RotationHandleCenter(turning)).Length <= HandleRadius + 4)
        {
            _drag = DragKind.Rotate;
            _previewYaw = turning.YawDeg;
            CaptureMouse();
            InvalidateVisual();
            return;
        }

        var hit = HitTestDevice(point);
        var additive = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        if (hit is null)
        {
            if (!additive)
            {
                _shell.SelectOnly(null);
            }

            _drag = DragKind.Band;
        }
        else
        {
            if (additive)
            {
                hit.IsSelected = !hit.IsSelected;
            }
            else if (!hit.IsSelected)
            {
                _shell.SelectOnly(hit.Id);
            }

            _drag = _shell.CanEditLayout && hit.IsSelected ? DragKind.Move : DragKind.None;
            _dragOffset = default;
        }

        CaptureMouse();
        InvalidateVisual();
    }

    /// <inheritdoc />
    protected override void OnMouseMove(MouseEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnMouseMove(e);
        if (_drag == DragKind.None)
        {
            return;
        }

        var point = e.GetPosition(this);
        switch (_drag)
        {
            case DragKind.Pan:
                _origin += point - _lastPoint;
                break;
            case DragKind.Move:
                _dragOffset = point - _pressPoint;
                break;
            case DragKind.Rotate when RotationHandleTarget() is { } turning:
                var center = ToScreen(turning.X, turning.Y);
                var step = (Keyboard.Modifiers & ModifierKeys.Alt) != 0 ? 1 : RotateSnapDeg;
                _previewYaw = SnapAngle(Math.Atan2(center.Y - point.Y, point.X - center.X) * 180 / Math.PI, step);
                break;
        }

        _lastPoint = point;
        InvalidateVisual();
    }

    /// <inheritdoc />
    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnMouseUp(e);
        var drag = _drag;
        _drag = DragKind.None;
        ReleaseMouseCapture();

        if (drag == DragKind.Move && _shell is not null && (Math.Abs(_dragOffset.X) > 2 || Math.Abs(_dragOffset.Y) > 2))
        {
            var snap = (Keyboard.Modifiers & ModifierKeys.Alt) != 0 ? 0 : SnapMm;
            _shell.MoveSelected(_dragOffset.X / _scale, -_dragOffset.Y / _scale, snap);
        }
        else if (drag == DragKind.Band && _shell is not null)
        {
            SelectInBand(new Rect(_pressPoint, _lastPoint), (Keyboard.Modifiers & ModifierKeys.Control) != 0);
        }
        else if (drag == DragKind.Rotate && _shell is not null)
        {
            _shell.SetSelectedYaw(_previewYaw);
        }

        _dragOffset = default;
        InvalidateVisual();
    }

    /// <inheritdoc />
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnMouseWheel(e);
        var point = e.GetPosition(this);
        var factor = e.Delta > 0 ? 1.15 : 1 / 1.15;
        var newScale = Math.Clamp(_scale * factor, MinScale, MaxScale);

        // Keep the point under the cursor fixed, the way every CAD tool zooms.
        var worldX = (point.X - _origin.X) / _scale;
        var worldY = (_origin.Y - point.Y) / _scale;
        _scale = newScale;
        _origin = new Vector(point.X - (worldX * _scale), point.Y + (worldY * _scale));
        InvalidateVisual();
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnKeyDown(e);
        if (_shell is null)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Delete:
                if (_shell.DeleteSelectedCommand.CanExecute(null))
                {
                    _shell.DeleteSelectedCommand.Execute(null);
                }

                break;
            case Key.Left or Key.Right or Key.Up or Key.Down:
                // The plan is drawn with +Y up, so the arrows map straight onto it.
                var (x, y) = KeyboardNudge.PlanDirection(e.Key)!.Value;
                var step = KeyboardNudge.StepMm(Keyboard.Modifiers);
                _shell.MoveSelected(x * step, y * step, 0);
                break;
            case Key.R:
                _shell.RotateSelected((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -15 : 15);
                break;
            case Key.F:
                FitToView();
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    /// <inheritdoc />
    protected override void OnDrop(DragEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnDrop(e);
        if (_shell is null || e.Data.GetData(DeviceTypeFormat) is not string typeId)
        {
            return;
        }

        var point = e.GetPosition(this);
        var snap = (Keyboard.Modifiers & ModifierKeys.Alt) != 0 ? 0 : SnapMm;
        _shell.AddDeviceAt(typeId, SnapValue((point.X - _origin.X) / _scale, snap), SnapValue((_origin.Y - point.Y) / _scale, snap));
        Focus();
    }

    /// <inheritdoc />
    protected override void OnDragOver(DragEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnDragOver(e);
        e.Effects = _shell?.CanEditLayout == true && e.Data.GetDataPresent(DeviceTypeFormat) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    private static double Reach(DeviceItemViewModel device) => Math.Max(device.WidthMm, device.DepthMm) / 2;

    private static double SnapValue(double value, double grid) => grid > 0 ? Math.Round(value / grid) * grid : value;

    /// <summary>Rounds an angle to the step and keeps it within 0 to 360.</summary>
    private static double SnapAngle(double degrees, double step) => ((Math.Round(degrees / step) * step % 360) + 360) % 360;

    /// <summary>
    /// The fill. While a run is active every device is filled with its operation-test state, so the layout reads as a
    /// status board; otherwise the category colors help tell devices apart while designing.
    /// </summary>
    private Color FillColor(DeviceItemViewModel device)
    {
        if (_shell?.IsRunning == true)
        {
            return device.StatusKind switch
            {
                DeviceStatusKind.Working => Color.FromRgb(214, 240, 222),
                DeviceStatusKind.Abnormal => Color.FromRgb(250, 208, 205),
                _ => Color.FromRgb(228, 230, 234),
            };
        }

        return device.Category switch
        {
            DeviceCategory.Plc => Color.FromRgb(221, 230, 244),
            DeviceCategory.Camera => Color.FromRgb(232, 224, 244),
            DeviceCategory.Motion => Color.FromRgb(250, 235, 212),
            DeviceCategory.DigitalIo => Color.FromRgb(222, 238, 240),
            _ => Color.FromRgb(234, 236, 239),
        };
    }

    /// <summary>The device the rotation handle belongs to: the only selected device, while the layout can be edited.</summary>
    private DeviceItemViewModel? RotationHandleTarget()
    {
        if (_shell is null || !_shell.CanEditLayout)
        {
            return null;
        }

        DeviceItemViewModel? only = null;
        foreach (var device in _shell.Devices)
        {
            if (device.IsSelected)
            {
                if (only is not null)
                {
                    return null;
                }

                only = device;
            }
        }

        return only;
    }

    /// <summary>Where the rotation handle is drawn: just beyond the device's front (+X) edge, so it turns with the device.</summary>
    private Point RotationHandleCenter(DeviceItemViewModel device)
    {
        var center = ToScreen(device.X, device.Y);
        var yaw = _drag == DragKind.Rotate ? _previewYaw : device.YawDeg;
        var radians = yaw * Math.PI / 180;
        var reach = (device.WidthMm * _scale / 2) + HandleGap;
        return new Point(center.X + (reach * Math.Cos(radians)), center.Y - (reach * Math.Sin(radians)));
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_shell is not null)
        {
            _shell.LayoutChanged -= InvalidateVisual;
            _shell.ProjectReplaced -= FitToView;
        }

        _shell = e.NewValue as ShellViewModel;
        if (_shell is not null)
        {
            _shell.LayoutChanged += InvalidateVisual;
            _shell.ProjectReplaced += FitToView;
        }

        FitToView();
    }

    private Point ToScreen(double xMm, double yMm) => new(_origin.X + (xMm * _scale), _origin.Y - (yMm * _scale));

    private DeviceItemViewModel? HitTestDevice(Point screen)
    {
        if (_shell is null)
        {
            return null;
        }

        var worldX = (screen.X - _origin.X) / _scale;
        var worldY = (_origin.Y - screen.Y) / _scale;

        // Last drawn is on top, so test in reverse.
        var ordered = DrawOrder();
        for (var i = ordered.Count - 1; i >= 0; i--)
        {
            var device = ordered[i];
            var radians = -device.YawDeg * Math.PI / 180;
            var dx = worldX - device.X;
            var dy = worldY - device.Y;
            var localX = (dx * Math.Cos(radians)) - (dy * Math.Sin(radians));
            var localY = (dx * Math.Sin(radians)) + (dy * Math.Cos(radians));
            if (Math.Abs(localX) <= device.WidthMm / 2 && Math.Abs(localY) <= device.DepthMm / 2)
            {
                return device;
            }
        }

        return null;
    }

    private void SelectInBand(Rect band, bool additive)
    {
        var ids = new List<string>();
        foreach (var device in _shell!.Devices)
        {
            if (band.Contains(ToScreen(device.X, device.Y)) || (additive && device.IsSelected))
            {
                ids.Add(device.Id);
            }
        }

        if (band.Width > 2 || band.Height > 2)
        {
            _shell.SelectMany(ids);
        }
    }

    private double GridStep()
    {
        // The smallest "nice" spacing that stays at least 12 pixels apart on screen.
        foreach (var step in new[] { 10.0, 50.0, 100.0, 500.0, 1000.0, 5000.0, 10000.0 })
        {
            if (step * _scale >= 12)
            {
                return step;
            }
        }

        return 50000;
    }

    private void DrawGrid(DrawingContext dc)
    {
        var step = GridStep();
        var major = step * 5;
        var firstX = Math.Floor(-_origin.X / _scale / step) * step;
        var lastX = (ActualWidth - _origin.X) / _scale;
        for (var x = firstX; x <= lastX; x += step)
        {
            var screen = _origin.X + (x * _scale);
            dc.DrawLine(IsMultiple(x, major) ? GridMajorPen : GridMinorPen, new Point(screen, 0), new Point(screen, ActualHeight));
        }

        var firstY = Math.Floor((_origin.Y - ActualHeight) / _scale / step) * step;
        var lastY = _origin.Y / _scale;
        for (var y = firstY; y <= lastY; y += step)
        {
            var screen = _origin.Y - (y * _scale);
            dc.DrawLine(IsMultiple(y, major) ? GridMajorPen : GridMinorPen, new Point(0, screen), new Point(ActualWidth, screen));
        }
    }

    private static bool IsMultiple(double value, double step) => Math.Abs((value / step) - Math.Round(value / step)) < 1e-6;

    private FormattedText Label(string text, double size, Brush brush) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, LabelFace, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    /// <summary>Devices from the lowest base to the highest; a stable sort keeps the list order among equals.</summary>
    private List<DeviceItemViewModel> DrawOrder() => _shell is null ? [] : [.. _shell.Devices.OrderBy(d => d.Z)];

    private Point ScreenCenter(DeviceItemViewModel device)
    {
        var center = ToScreen(device.X, device.Y);
        return device.IsSelected && _drag == DragKind.Move ? center + _dragOffset : center;
    }

    private void DrawBody(DrawingContext dc, DeviceItemViewModel device)
    {
        var center = ScreenCenter(device);
        var width = device.WidthMm * _scale;
        var depth = device.DepthMm * _scale;
        var pen = device.IsSelected ? SelectedPen : device.HasLayoutIssue ? IssuePen : OutlinePen;
        var yaw = device.IsSelected && _drag == DragKind.Rotate ? _previewYaw : device.YawDeg;

        // Screen Y points down, so a counter-clockwise yaw in the plant is negative here.
        dc.PushTransform(new RotateTransform(-yaw, center.X, center.Y));
        var rect = new Rect(center.X - (width / 2), center.Y - (depth / 2), width, depth);
        dc.DrawRoundedRectangle(new SolidColorBrush(FillColor(device)), pen, rect, 2, 2);

        // A short tick at the +X edge shows which way the device faces, without crossing the label.
        dc.DrawLine(pen, new Point(center.X + (width * 0.4), center.Y), new Point(center.X + (width / 2), center.Y));
        dc.Pop();
    }

    private void DrawLabels(DrawingContext dc, DeviceItemViewModel device)
    {
        var center = ScreenCenter(device);
        var width = device.WidthMm * _scale;
        var depth = device.DepthMm * _scale;

        // Long names under narrow devices would run into their neighbors, so they are shortened. The list shows them in full.
        const int MaxOutsideLabel = 14;
        var fullName = Label(device.DisplayName, 12, TextBrush);
        var fitsInside = width >= fullName.Width + 6;
        var label = !fitsInside && device.DisplayName.Length > MaxOutsideLabel ? device.DisplayName[..MaxOutsideLabel] + "…" : device.DisplayName;
        var name = Label(label, 12, TextBrush);
        var size = Label(string.Create(CultureInfo.InvariantCulture, $"{device.WidthMm:0}×{device.DepthMm:0}"), 10, MutedBrush);
        var running = _shell?.IsRunning == true;
        var word = running ? Label(device.StatusText, 11, Converters.StatusToBrushConverter.For(device.StatusKind)) : null;
        var blockWidth = Math.Max(name.Width, Math.Max(size.Width, word?.Width ?? 0));
        var blockHeight = name.Height + size.Height + (word?.Height ?? 0);
        var top = center.Y + (Math.Max(width, depth) / 2) + 2;
        if (width >= name.Width + 6 && depth >= name.Height + size.Height)
        {
            top = center.Y - ((name.Height + size.Height) / 2);
        }

        // Stacked devices, such as a robot on a table, would otherwise print their names on top of each other.
        var block = new Rect(center.X - (blockWidth / 2), top, blockWidth, blockHeight);
        for (var tries = 0; tries < 6 && _labelRects.Any(r => r.IntersectsWith(block)); tries++)
        {
            block.Y = _labelRects.Where(r => r.IntersectsWith(block)).Max(r => r.Bottom) + 1;
        }

        _labelRects.Add(block);
        top = block.Y;
        dc.DrawText(name, new Point(center.X - (name.Width / 2), top));
        dc.DrawText(size, new Point(center.X - (size.Width / 2), top + name.Height));

        if (word is not null)
        {
            DrawStatus(dc, device, center, Math.Max(width, depth) / 2);
            dc.DrawText(word, new Point(center.X - (word.Width / 2), top + name.Height + size.Height));
        }

        if (RotationHandleTarget() == device)
        {
            DrawRotationHandle(dc, device, center);
        }
    }

    /// <summary>A round badge with the state's symbol toward the device's top-left corner.</summary>
    private void DrawStatus(DrawingContext dc, DeviceItemViewModel device, Point center, double reach)
    {
        var brush = Converters.StatusToBrushConverter.For(device.StatusKind);
        var badge = new Point(center.X - Math.Min(reach, 40), center.Y - Math.Min(reach, 40));
        dc.DrawEllipse(brush, WhitePen, badge, 9, 9);
        var glyph = Label(device.StatusGlyph, 11, Brushes.White);
        dc.DrawText(glyph, new Point(badge.X - (glyph.Width / 2), badge.Y - (glyph.Height / 2)));
    }

    private void DrawRotationHandle(DrawingContext dc, DeviceItemViewModel device, Point center)
    {
        var handle = RotationHandleCenter(device);
        dc.DrawLine(BandPen, center, handle);
        dc.DrawEllipse(Brushes.White, SelectedPen, handle, HandleRadius, HandleRadius);
        if (_drag == DragKind.Rotate)
        {
            var angle = Label(string.Create(CultureInfo.InvariantCulture, $"{_previewYaw:0}°"), 12, TextBrush);
            dc.DrawText(angle, new Point(handle.X + 10, handle.Y - angle.Height - 4));
        }
    }

    private void DrawRulers(DrawingContext dc)
    {
        dc.DrawRectangle(RulerBrush, null, new Rect(0, 0, ActualWidth, RulerSize));
        dc.DrawRectangle(RulerBrush, null, new Rect(0, 0, RulerSize, ActualHeight));
        dc.DrawLine(RulerPen, new Point(0, RulerSize), new Point(ActualWidth, RulerSize));
        dc.DrawLine(RulerPen, new Point(RulerSize, 0), new Point(RulerSize, ActualHeight));

        var step = GridStep() * 5;
        var firstX = Math.Floor((RulerSize - _origin.X) / _scale / step) * step;
        for (var x = firstX; _origin.X + (x * _scale) < ActualWidth; x += step)
        {
            var screen = _origin.X + (x * _scale);
            if (screen < RulerSize)
            {
                continue;
            }

            dc.DrawLine(RulerPen, new Point(screen, RulerSize - 6), new Point(screen, RulerSize));
            dc.DrawText(Label(x.ToString("0", CultureInfo.InvariantCulture), 10, MutedBrush), new Point(screen + 2, 3));
        }

        var firstY = Math.Floor((_origin.Y - ActualHeight) / _scale / step) * step;
        for (var y = firstY; _origin.Y - (y * _scale) > RulerSize; y += step)
        {
            var screen = _origin.Y - (y * _scale);
            if (screen > ActualHeight)
            {
                continue;
            }

            dc.DrawLine(RulerPen, new Point(RulerSize - 6, screen), new Point(RulerSize, screen));
            dc.PushTransform(new RotateTransform(-90, 3, screen));
            dc.DrawText(Label(y.ToString("0", CultureInfo.InvariantCulture), 10, MutedBrush), new Point(5, screen));
            dc.Pop();
        }

        dc.DrawRectangle(RulerBrush, null, new Rect(0, 0, RulerSize, RulerSize));
    }

    private void DrawScaleBar(DrawingContext dc)
    {
        var step = GridStep() * 5;
        var length = step * _scale;
        var y = ActualHeight - 16;
        var x = ActualWidth - length - 20;
        dc.DrawLine(RulerPen, new Point(x, y), new Point(x + length, y));
        dc.DrawLine(RulerPen, new Point(x, y - 4), new Point(x, y + 4));
        dc.DrawLine(RulerPen, new Point(x + length, y - 4), new Point(x + length, y + 4));
        var text = Label(step >= 1000 ? string.Create(CultureInfo.InvariantCulture, $"{step / 1000:0.#} m") : string.Create(CultureInfo.InvariantCulture, $"{step:0} mm"), 11, MutedBrush);
        dc.DrawText(text, new Point(x + ((length - text.Width) / 2), y - text.Height - 3));
    }
}
