using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using VirtualVision.ViewModels;
using VirtualVision.Views;

namespace VirtualVision;

/// <summary>The main window. Everything here is view plumbing: the timer, drag start and window closing.</summary>
public partial class MainWindow : Window
{
    private readonly ShellViewModel _shell;
    private readonly DispatcherTimer _timer;
    private Point _paletteDragStart;
    private bool _tickRunning;
    private bool _closingConfirmed;

    /// <summary>Creates the window.</summary>
    /// <param name="shell">The main view model.</param>
    public MainWindow(ShellViewModel shell)
    {
        _shell = shell;
        InitializeComponent();
        DataContext = shell;

        // About 30 Hz: smooth enough to watch, and the engine never waits for it.
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += OnTick;
        _timer.Start();
        Closing += OnClosing;
    }

    private async void OnTick(object? sender, EventArgs e)
    {
        // A tick that takes longer than the interval must not pile up behind itself.
        if (_tickRunning)
        {
            return;
        }

        _tickRunning = true;
        try
        {
            await _shell.TickAsync();
        }
        finally
        {
            _tickRunning = false;
        }
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_closingConfirmed)
        {
            return;
        }

        if (!_shell.ConfirmClose())
        {
            e.Cancel = true;
            return;
        }

        // Ports must be released before the process exits, so finish shutting down first and then close for real.
        e.Cancel = true;
        _timer.Stop();
        await _shell.DisposeAsync();
        _closingConfirmed = true;

        // DisposeAsync may finish synchronously, and Close is not allowed while Closing is still being raised.
        _ = Dispatcher.BeginInvoke(Close);
    }

    private void Palette_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) => _paletteDragStart = e.GetPosition(this);

    private void Palette_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || sender is not Button { DataContext: PaletteItem item } button)
        {
            return;
        }

        var moved = e.GetPosition(this) - _paletteDragStart;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        DragDrop.DoDragDrop(button, new DataObject(LayoutCanvas.DeviceTypeFormat, item.Type.Id), DragDropEffects.Copy);
    }

    private void FitButton_Click(object sender, RoutedEventArgs e) => Canvas2D.FitToView();

    private void PropertyField_KeyDown(object sender, KeyEventArgs e)
    {
        // Enter commits a number field, so a typed position takes effect without leaving the field.
        if (e.Key == Key.Enter && sender is TextBox box)
        {
            box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        }
    }
}
