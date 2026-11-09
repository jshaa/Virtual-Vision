using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VirtualVision.Abstractions;
using VirtualVision.Application.Cad;
using VirtualVision.Application.Projects;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.ViewModels;

/// <summary>A length unit choice.</summary>
/// <param name="DisplayName">Its label.</param>
/// <param name="MillimetersPerUnit">The size of one unit.</param>
public sealed record UnitChoice(string DisplayName, double MillimetersPerUnit);

/// <summary>An up axis choice.</summary>
/// <param name="Value">The axis.</param>
/// <param name="DisplayName">Its label.</param>
public sealed record UpChoice(UpAxis Value, string DisplayName);

/// <summary>A side of the model that can be measured.</summary>
/// <param name="DisplayName">Its label.</param>
/// <param name="Side">0 for width, 1 for depth, 2 for height.</param>
public sealed record MeasuredSide(string DisplayName, int Side);

/// <summary>
/// Decides how a CAD file maps to real size before it is placed. The computed size is shown in mm, cm and m as choices
/// change, so a wrong unit is obvious. When only one real measurement is known, entering it sets the scale directly.
/// </summary>
public sealed partial class CadImportViewModel : ObservableObject
{
    private readonly CadInspection _inspection;

    [ObservableProperty]
    private UnitChoice _selectedUnit;

    [ObservableProperty]
    private UpChoice _selectedUp;

    [ObservableProperty]
    private string _displayName;

    [ObservableProperty]
    private DeviceTypeDescriptor? _selectedType;

    [ObservableProperty]
    private MeasuredSide _calibrationSide;

    [ObservableProperty]
    private string _calibrationValue = string.Empty;

    [ObservableProperty]
    private string _calibrationError = string.Empty;

    /// <summary>Creates the view model.</summary>
    /// <param name="inspection">What is known about the file.</param>
    /// <param name="deviceTypes">Device types to choose from when placing a new device. Empty when changing an existing one.</param>
    /// <param name="defaultType">The type chosen at first.</param>
    /// <param name="existing">The current settings, when editing a model already placed.</param>
    public CadImportViewModel(CadInspection inspection, IReadOnlyList<DeviceTypeDescriptor> deviceTypes, DeviceTypeDescriptor? defaultType, ModelReference? existing = null)
    {
        ArgumentNullException.ThrowIfNull(inspection);
        _inspection = inspection;
        DeviceTypes = deviceTypes;
        _selectedType = defaultType;
        _displayName = Path.GetFileNameWithoutExtension(inspection.SourcePath);

        Units = new ObservableCollection<UnitChoice>(LengthUnits.All.Select(u => new UnitChoice(u.Name, u.MillimetersPerUnit)));
        UpChoices =
        [
            new(UpAxis.PlusZ, Loc.T("+Z (기본)")),
            new(UpAxis.PlusY, Loc.T("+Y (SolidWorks 기본)")),
            new(UpAxis.PlusX, "+X"),
            new(UpAxis.MinusZ, "-Z"),
            new(UpAxis.MinusY, "-Y"),
            new(UpAxis.MinusX, "-X"),
        ];
        Sides = [new(Loc.T("가로 (X)"), 0), new(Loc.T("세로 (Y)"), 1), new(Loc.T("높이 (Z)"), 2)];
        _calibrationSide = Sides[2];

        var perUnit = existing?.MillimetersPerUnit ?? inspection.SuggestedMillimetersPerUnit;
        _selectedUnit = UnitFor(perUnit);
        _selectedUp = UpChoices.First(c => c.Value == (existing?.Up ?? inspection.SuggestedUp));
        ApplyCalibrationCommand = new RelayCommand(ApplyCalibration);
    }

    /// <summary>Raised when the size or orientation changes, so the preview can follow.</summary>
    public event Action? PreviewChanged;

    /// <summary>The CAD file.</summary>
    public string SourcePath => _inspection.SourcePath;

    /// <summary>The file's name.</summary>
    public string FileName => Path.GetFileName(_inspection.SourcePath);

    /// <summary>The file's format and origin.</summary>
    public string FormatText => string.IsNullOrEmpty(_inspection.OriginatingSystem)
        ? _inspection.FormatName
        : $"{_inspection.FormatName} ({_inspection.OriginatingSystem})";

    /// <summary>What the file says about its unit.</summary>
    public string DeclaredUnitText => _inspection.DeclaresUnit
        ? Loc.F("파일에 선언됨: {0} (mm로 자동 변환)", _inspection.DeclaredUnitName)
        : _inspection.DeclaredUnitName + Loc.T(". 아래에서 지정하세요.");

    /// <summary>True when the file does not state its unit, so it must be chosen.</summary>
    public bool CanChooseUnit => !_inspection.DeclaresUnit;

    /// <summary>The extents in file units.</summary>
    public string RawSizeText => string.Create(CultureInfo.InvariantCulture, $"{_inspection.Bounds.SizeX:0.###} × {_inspection.Bounds.SizeY:0.###} × {_inspection.Bounds.SizeZ:0.###}");

    /// <summary>Mesh size.</summary>
    public string TriangleText => _inspection.TriangleCount.ToString("N0", CultureInfo.InvariantCulture) + Loc.T("개 삼각형");

    /// <summary>The unit choices.</summary>
    public ObservableCollection<UnitChoice> Units { get; }

    /// <summary>The up axis choices.</summary>
    public IReadOnlyList<UpChoice> UpChoices { get; }

    /// <summary>The sides a measurement can be entered for.</summary>
    public IReadOnlyList<MeasuredSide> Sides { get; }

    /// <summary>The device types to choose from. Empty when changing an existing device's model.</summary>
    public IReadOnlyList<DeviceTypeDescriptor> DeviceTypes { get; }

    /// <summary>True when placing a new device.</summary>
    public bool IsNewDevice => DeviceTypes.Count > 0;

    /// <summary>The computed real size.</summary>
    public Dimensions3D RealSize => CadTransform.RealSize(_inspection.Bounds, SelectedUnit.MillimetersPerUnit, SelectedUp.Value);

    /// <summary>The real size in mm, cm and m.</summary>
    public string RealSizeText => LengthUnits.DescribeSize(RealSize);

    /// <summary>A warning when the size suggests a wrong unit.</summary>
    public string Warning => CadLibrary.PlausibilityWarning(RealSize) ?? string.Empty;

    /// <summary>Sets the scale from a known real measurement.</summary>
    public IRelayCommand ApplyCalibrationCommand { get; }

    /// <summary>Builds the settings to store with the device.</summary>
    /// <returns>The model reference.</returns>
    public ModelReference BuildReference()
    {
        var size = RealSize;
        return new ModelReference
        {
            Path = _inspection.SourcePath,
            MillimetersPerUnit = SelectedUnit.MillimetersPerUnit,
            Up = SelectedUp.Value,
            WidthMm = size.WidthMm,
            DepthMm = size.DepthMm,
            HeightMm = size.HeightMm,
        };
    }

    partial void OnSelectedUnitChanged(UnitChoice value) => NotifySize();

    partial void OnSelectedUpChanged(UpChoice value) => NotifySize();

    private void NotifySize()
    {
        OnPropertyChanged(nameof(RealSize));
        OnPropertyChanged(nameof(RealSizeText));
        OnPropertyChanged(nameof(Warning));
        PreviewChanged?.Invoke();
    }

    private UnitChoice UnitFor(double perUnit)
    {
        var known = Units.FirstOrDefault(u => Math.Abs(u.MillimetersPerUnit - perUnit) < 1e-9);
        if (known is not null)
        {
            return known;
        }

        var custom = new UnitChoice(Loc.F("보정값 (1단위 = {0:0.####} mm)", perUnit), perUnit);
        Units.Add(custom);
        return custom;
    }

    private void ApplyCalibration()
    {
        if (!double.TryParse(CalibrationValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var real) || real <= 0)
        {
            CalibrationError = Loc.T("실측값은 0보다 큰 숫자(mm)여야 합니다.");
            return;
        }

        // Measured at a scale of one, so the ratio to the real measurement is exactly the unit's size.
        var atUnitScale = CadTransform.RealSize(_inspection.Bounds, 1, SelectedUp.Value);
        var modelSide = CalibrationSide.Side switch
        {
            0 => atUnitScale.WidthMm,
            1 => atUnitScale.DepthMm,
            _ => atUnitScale.HeightMm,
        };
        if (modelSide <= 0)
        {
            CalibrationError = Loc.T("이 방향으로는 모델에 두께가 없습니다.");
            return;
        }

        CalibrationError = string.Empty;
        SelectedUnit = UnitFor(real / modelSide);
    }
}
