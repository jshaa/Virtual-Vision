using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using HelixToolkit.Wpf;
using VirtualVision.Application.Cad;
using VirtualVision.Scene3D;
using VirtualVision.ViewModels;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.Views;

/// <summary>Shows how a CAD file will land at real size, on a floor grid, before it is placed.</summary>
public partial class CadImportWindow : Window
{
    private readonly CadImportViewModel _viewModel;
    private readonly CadLibrary _library;
    private readonly List<Visual3D> _visuals = [];
    private CadMesh? _mesh;
    private double _framedAtLongestSide;

    /// <summary>Creates the window.</summary>
    /// <param name="viewModel">The settings being decided.</param>
    /// <param name="library">Loads the file's mesh.</param>
    public CadImportWindow(CadImportViewModel viewModel, CadLibrary library)
    {
        _viewModel = viewModel;
        _library = library;
        InitializeComponent();
        DataContext = viewModel;
        viewModel.PreviewChanged += ShowPreview;
        Loaded += OnLoaded;
        Closed += (_, _) => viewModel.PreviewChanged -= ShowPreview;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        PreviewNote.Text = Loc.T("미리보기 준비 중...");
        try
        {
            _mesh = await _library.LoadMeshAsync(_viewModel.SourcePath);
            PreviewNote.Text = string.Empty;
            ShowPreview();
        }
        catch (CadFormatException ex)
        {
            PreviewNote.Text = Loc.T("미리보기를 표시할 수 없습니다: ") + ex.Message;
        }
    }

    private void ShowPreview()
    {
        if (_mesh is null)
        {
            return;
        }

        foreach (var visual in _visuals)
        {
            Preview.Children.Remove(visual);
        }

        _visuals.Clear();
        var size = _viewModel.RealSize;
        var model = PrimitiveModelFactory.BuildFromMesh(_mesh, _viewModel.SelectedUnit.MillimetersPerUnit, _viewModel.SelectedUp.Value, Color.FromRgb(0x78, 0x8C, 0xA8));
        Add(new ModelVisual3D { Content = model });

        // A floor grid at real spacing is the scale reference: a wrong unit looks wrong against it.
        var longestM = Math.Max(size.WidthMm, Math.Max(size.DepthMm, size.HeightMm)) / 1000;
        var spacing = GridSpacing(longestM);
        var floor = Math.Max(spacing * 4, Math.Ceiling(Math.Max(size.WidthMm, size.DepthMm) / 1000 * 1.6 / spacing) * spacing);
        Add(new GridLinesVisual3D
        {
            Width = floor,
            Length = floor,
            MinorDistance = spacing,
            MajorDistance = spacing * 5,
            Thickness = spacing / 40,
            Fill = new SolidColorBrush(Color.FromRgb(0xB4, 0xBB, 0xC6)),
        });
        PreviewNote.Text = Loc.F("격자 한 칸 = {0:0} mm", spacing * 1000);

        // Reframe only when the scale really changes, so turning the up axis does not lose the user's viewpoint.
        if (Math.Abs(longestM - _framedAtLongestSide) > 1e-6)
        {
            _framedAtLongestSide = longestM;
            _ = Dispatcher.BeginInvoke(() => Preview.ZoomExtents(), System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    private static double GridSpacing(double longestMeters)
    {
        foreach (var candidate in new[] { 0.001, 0.005, 0.01, 0.05, 0.1, 0.5, 1.0, 5.0 })
        {
            if (longestMeters / candidate <= 12)
            {
                return candidate;
            }
        }

        return 10;
    }

    private void Add(Visual3D visual)
    {
        _visuals.Add(visual);
        Preview.Children.Add(visual);
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
