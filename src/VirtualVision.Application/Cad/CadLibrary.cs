using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VirtualVision.Abstractions;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.Application.Cad;

/// <summary>Converts STEP and IGES files to meshes. Behind an interface because the kernel is a separate, optional install.</summary>
public interface ICadConverter
{
    /// <summary>True when the converter can run on this PC.</summary>
    bool IsAvailable { get; }

    /// <summary>Converts a file to a binary STL in millimeters.</summary>
    /// <param name="source">The STEP or IGES file.</param>
    /// <param name="output">The STL to write.</param>
    /// <param name="cancellationToken">Stops the conversion.</param>
    /// <returns>A task that completes when the file is written.</returns>
    /// <exception cref="CadFormatException">The file could not be converted.</exception>
    Task ConvertAsync(string source, string output, CancellationToken cancellationToken);
}

/// <summary>Runs the OpenCascade converter script in its own process, so a kernel crash cannot take the application down.</summary>
public sealed class PythonCadConverter : ICadConverter
{
    /// <summary>Environment variable naming the Python interpreter that has the CAD kernel installed.</summary>
    public const string PythonVariable = "VIRTUALVISION_CAD_PYTHON";

    private readonly string? _python;
    private readonly string _script;

    /// <summary>Creates the converter.</summary>
    /// <param name="python">The interpreter, or null to use the standard location under the user's data folder.</param>
    /// <param name="script">The conversion script.</param>
    public PythonCadConverter(string? python, string script)
    {
        _python = python;
        _script = script;
    }

    /// <inheritdoc />
    public bool IsAvailable => _python is not null && File.Exists(_python) && File.Exists(_script);

    /// <summary>The bundled runtime's interpreter, relative to the install folder. build/publish.ps1 puts it there.</summary>
    public static readonly string BundledPython = Path.Combine("tools", "cad", "runtime", "python.exe");

    /// <summary>
    /// Finds the interpreter: the environment variable first, then the runtime bundled with the install, then the folder
    /// <c>vv cad setup</c> installs to.
    /// </summary>
    /// <param name="userDataRoot">The user's data folder.</param>
    /// <returns>The converter.</returns>
    public static PythonCadConverter Locate(string userDataRoot) => Locate(userDataRoot, AppContext.BaseDirectory);

    /// <summary>Finds the interpreter for an install folder. See <see cref="Locate(string)"/>.</summary>
    /// <param name="userDataRoot">The user's data folder.</param>
    /// <param name="installDirectory">The folder holding the executable and tools.</param>
    /// <returns>The converter.</returns>
    public static PythonCadConverter Locate(string userDataRoot, string installDirectory)
    {
        var fromEnvironment = Environment.GetEnvironmentVariable(PythonVariable);
        var bundled = Path.Combine(installDirectory, BundledPython);
        var python = !string.IsNullOrWhiteSpace(fromEnvironment) ? fromEnvironment
            : File.Exists(bundled) ? bundled
            : Path.Combine(userDataRoot, "cad-python", "Scripts", "python.exe");
        return new PythonCadConverter(python, Path.Combine(installDirectory, "tools", "cad", "cad_to_stl.py"));
    }

    /// <summary>The interpreter this converter uses, or null.</summary>
    public string? Python => _python;

    /// <inheritdoc />
    public async Task ConvertAsync(string source, string output, CancellationToken cancellationToken)
    {
        if (!IsAvailable)
        {
            throw new CadFormatException(CadLibrary.ConverterMissingMessage);
        }

        var start = new ProcessStartInfo(_python!)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        start.ArgumentList.Add(_script);
        start.ArgumentList.Add(source);
        start.ArgumentList.Add(output);
        start.Environment["PYTHONUTF8"] = "1";

        // A Python installed on the PC must not redirect the bundled runtime to its own libraries.
        start.Environment.Remove("PYTHONHOME");
        start.Environment.Remove("PYTHONPATH");

        using var process = Process.Start(start) ?? throw new CadFormatException(Loc.T("CAD 변환기를 시작할 수 없습니다."));
        var outputText = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errorText = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        var lines = (await outputText.ConfigureAwait(false)).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (process.ExitCode == 0)
        {
            return;
        }

        var message = await errorText.ConfigureAwait(false);
        var last = lines.LastOrDefault(l => l.StartsWith('{'));
        if (last is not null)
        {
            using var document = JsonDocument.Parse(last);
            if (document.RootElement.TryGetProperty("error", out var error))
            {
                message = error.GetString() ?? message;
            }
        }

        throw new CadFormatException(Loc.F("CAD 파일을 변환할 수 없습니다: {0}", message.Trim()));
    }
}

/// <summary>What is known about a CAD file before it is placed.</summary>
/// <param name="SourcePath">The file.</param>
/// <param name="FormatName">Its format, for display.</param>
/// <param name="Bounds">Extents of the mesh, in mesh units.</param>
/// <param name="TriangleCount">Size of the mesh.</param>
/// <param name="DeclaresUnit">True when the file states its unit, so the suggested unit can be trusted.</param>
/// <param name="DeclaredUnitName">The stated unit's name, or an explanation.</param>
/// <param name="SuggestedMillimetersPerUnit">The unit to start from.</param>
/// <param name="SuggestedUp">The up axis to start from.</param>
/// <param name="OriginatingSystem">The CAD system that wrote the file, if known.</param>
public sealed record CadInspection(
    string SourcePath,
    string FormatName,
    CadBounds Bounds,
    int TriangleCount,
    bool DeclaresUnit,
    string DeclaredUnitName,
    double SuggestedMillimetersPerUnit,
    UpAxis SuggestedUp,
    string OriginatingSystem);

/// <summary>
/// Turns CAD files into measured meshes. Conversions are cached by file identity, because a large STEP assembly takes
/// tens of seconds and is opened every time its project is.
/// </summary>
public sealed class CadLibrary
{
    /// <summary>Shown when a STEP or IGES file is opened without the kernel installed.</summary>
    public static string ConverterMissingMessage =>
        Loc.T("STEP/IGES를 읽으려면 CAD 변환기를 한 번 설치해야 합니다.\n명령 프롬프트에서 다음을 실행하세요: vv cad setup\n\n설치 없이 사용하려면 CAD 프로그램에서 STL로 내보내 불러오세요.");

    /// <summary>Shown for native SolidWorks files. Their format is closed, and reading them needs SolidWorks itself.</summary>
    public static string SolidWorksMessage =>
        Loc.T("SolidWorks 원본 파일(.SLDPRT, .SLDASM)은 형식이 비공개라 직접 읽을 수 없습니다.\n\n") +
        Loc.T("SolidWorks에서 [다른 이름으로 저장]으로 STEP(*.step) 또는 STL로 내보낸 뒤 불러오세요. ") +
        Loc.T("조립품은 STEP으로 내보내면 위치 관계와 단위가 함께 저장됩니다.");

    private readonly string _cacheDirectory;
    private readonly ICadConverter _converter;

    /// <summary>Creates a library.</summary>
    /// <param name="cacheDirectory">Where converted meshes are kept.</param>
    /// <param name="converter">Converts STEP and IGES files.</param>
    public CadLibrary(string cacheDirectory, ICadConverter converter)
    {
        _cacheDirectory = cacheDirectory;
        _converter = converter;
    }

    /// <summary>The file types offered in file dialogs.</summary>
    public static string FileFilter =>
        Loc.T("CAD 모델 (*.stl;*.step;*.stp;*.iges;*.igs;*.obj)|*.stl;*.step;*.stp;*.iges;*.igs;*.obj|SolidWorks 원본 (*.sldprt;*.sldasm)|*.sldprt;*.sldasm|모든 파일 (*.*)|*.*");

    /// <summary>Reads a file and works out what can be said about its size.</summary>
    /// <param name="path">The file.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    /// <returns>The findings.</returns>
    /// <exception cref="CadFormatException">The file cannot be used, with instructions.</exception>
    public async Task<CadInspection> InspectAsync(string path, CancellationToken cancellationToken = default)
    {
        var mesh = await LoadMeshAsync(path, cancellationToken).ConfigureAwait(false);
        var extension = Path.GetExtension(path).ToLowerInvariant();
        switch (extension)
        {
            case ".step" or ".stp":
                var header = StepHeader.Read(path);

                // The kernel converts to millimeters while reading, so the mesh is in mm whatever the file declared.
                return new CadInspection(path, "STEP", mesh.Bounds, mesh.TriangleCount, header.MillimetersPerUnit is not null, header.UnitName, 1, UpFromSystem(header.OriginatingSystem), header.OriginatingSystem);
            case ".iges" or ".igs":
                return new CadInspection(path, "IGES", mesh.Bounds, mesh.TriangleCount, true, Loc.T("파일에 지정됨"), 1, UpAxis.PlusZ, string.Empty);
            case ".stl":
                var stlHeader = StlReader.ReadHeader(path);
                return new CadInspection(path, "STL", mesh.Bounds, mesh.TriangleCount, false, Loc.T("STL은 단위 정보가 없습니다"), SuggestUnit(mesh.Bounds), SuggestUpForStl(stlHeader, mesh.Bounds), string.Empty);
            default:
                return new CadInspection(path, "OBJ", mesh.Bounds, mesh.TriangleCount, false, Loc.T("OBJ는 단위 정보가 없습니다"), SuggestUnit(mesh.Bounds), UpAxis.PlusZ, string.Empty);
        }
    }

    /// <summary>Loads a file's mesh, converting and caching it if needed.</summary>
    /// <param name="path">The file.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    /// <returns>The mesh, in file units (millimeters for STEP and IGES).</returns>
    /// <exception cref="CadFormatException">The file cannot be used, with instructions.</exception>
    public async Task<CadMesh> LoadMeshAsync(string path, CancellationToken cancellationToken = default)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is ".sldprt" or ".sldasm")
        {
            throw new CadFormatException(SolidWorksMessage);
        }

        if (!File.Exists(path))
        {
            throw new CadFormatException(Loc.F("파일을 찾을 수 없습니다: {0}", path));
        }

        switch (extension)
        {
            case ".stl":
                return await Task.Run(() => StlReader.Read(path), cancellationToken).ConfigureAwait(false);
            case ".obj":
                return await Task.Run(() => ObjReader.Read(path), cancellationToken).ConfigureAwait(false);
            case ".step" or ".stp" or ".iges" or ".igs":
                var meshFile = await ConvertWithCacheAsync(path, cancellationToken).ConfigureAwait(false);
                return await Task.Run(() => StlReader.Read(meshFile), cancellationToken).ConfigureAwait(false);
            default:
                throw new CadFormatException(Loc.F("지원하지 않는 형식입니다: {0}\nSTL, STEP, IGES, OBJ로 내보내 불러오세요.", extension));
        }
    }

    /// <summary>Checks a size for signs of a wrong unit, so the mistake is caught before anything is placed.</summary>
    /// <param name="size">The computed real size.</param>
    /// <returns>A warning, or null when the size looks plausible for factory equipment.</returns>
    public static string? PlausibilityWarning(Dimensions3D size)
    {
        var longest = Math.Max(size.WidthMm, Math.Max(size.DepthMm, size.HeightMm));
        if (longest < 5)
        {
            return Loc.F("가장 긴 변이 {0:0.###} mm입니다. 단위가 m나 inch가 아닌지 확인하세요.", longest);
        }

        if (longest > 50_000)
        {
            return Loc.F("가장 긴 변이 {0:0.#} m입니다. 단위가 mm가 아닌지 확인하세요.", longest / 1000);
        }

        return null;
    }

    private static double SuggestUnit(CadBounds bounds)
    {
        // Equipment is rarely under 10 mm or over 100 m, so a very small number in a unitless file is probably meters.
        return bounds.LongestSide <= 10 ? 1000 : 1;
    }

    private static UpAxis UpFromSystem(string system) =>
        system.Contains("solidworks", StringComparison.OrdinalIgnoreCase) ? UpAxis.PlusY : UpAxis.PlusZ;

    private static UpAxis SuggestUpForStl(string header, CadBounds bounds)
    {
        // SolidWorks writes binary STL headers of "solid <name>" and defaults to Y up. Parts drawn on its front plane
        // also extrude toward negative Z, which together is a strong hint. It is only a starting value: the user confirms it.
        var looksLikeSolidWorks = header.StartsWith("solid ", StringComparison.Ordinal) && bounds.MaxZ <= 0.001 && bounds.MinY >= -0.001;
        return looksLikeSolidWorks ? UpAxis.PlusY : UpAxis.PlusZ;
    }

    private async Task<string> ConvertWithCacheAsync(string path, CancellationToken cancellationToken)
    {
        if (!_converter.IsAvailable)
        {
            throw new CadFormatException(ConverterMissingMessage);
        }

        Directory.CreateDirectory(_cacheDirectory);
        var info = new FileInfo(path);
        var identity = string.Create(CultureInfo.InvariantCulture, $"{info.FullName.ToUpperInvariant()}|{info.Length}|{info.LastWriteTimeUtc.Ticks}");
        var name = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..32] + ".stl";
        var cached = Path.Combine(_cacheDirectory, name);
        if (!File.Exists(cached))
        {
            await _converter.ConvertAsync(path, cached, cancellationToken).ConfigureAwait(false);
        }

        return cached;
    }
}
