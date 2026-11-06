using System.Globalization;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;

namespace VirtualVision.Infrastructure.Mx;

/// <summary>Which registry view a COM class lives in. 32-bit and 64-bit programs see different class registrations.</summary>
public enum ClassView
{
    /// <summary>Seen by 32-bit programs.</summary>
    X86,

    /// <summary>Seen by 64-bit programs.</summary>
    X64,
}

/// <summary>The part of the registry under Software\Classes that COM reads. Abstract so installs can be tested without a registry.</summary>
public interface IClassRegistry
{
    /// <summary>Reads a string value.</summary>
    /// <param name="view">Registry view.</param>
    /// <param name="key">Key path below Software\Classes.</param>
    /// <param name="name">Value name, or null for the default value.</param>
    /// <returns>The value, or null when the key or value does not exist.</returns>
    string? Get(ClassView view, string key, string? name);

    /// <summary>Writes a string value, creating the key.</summary>
    /// <param name="view">Registry view.</param>
    /// <param name="key">Key path below Software\Classes.</param>
    /// <param name="name">Value name, or null for the default value.</param>
    /// <param name="value">The value.</param>
    void Set(ClassView view, string key, string? name, string value);

    /// <summary>True when the key exists.</summary>
    /// <param name="view">Registry view.</param>
    /// <param name="key">Key path below Software\Classes.</param>
    /// <returns>True when it exists.</returns>
    bool Exists(ClassView view, string key);

    /// <summary>True when the key exists in what COM sees: this hive, or the machine-wide classes behind a per-user hive.</summary>
    /// <param name="view">Registry view.</param>
    /// <param name="key">Key path below Software\Classes.</param>
    /// <returns>True when COM would find it.</returns>
    bool ExistsForCom(ClassView view, string key);

    /// <summary>Deletes a key and everything below it. Does nothing when it does not exist.</summary>
    /// <param name="view">Registry view.</param>
    /// <param name="key">Key path below Software\Classes.</param>
    void Delete(ClassView view, string key);
}

/// <summary>One MX Component class and the VirtualVision class that stands in for it.</summary>
/// <param name="Name">The product's class name.</param>
/// <param name="ProductClassId">The product's class ID, which programs ask for.</param>
/// <param name="ShimClassId">VirtualVision's class ID.</param>
/// <param name="ProgId">The product's version-independent ProgID.</param>
/// <param name="View">Which programs use it.</param>
/// <param name="IsControl">True when programs may paste it on a form.</param>
public sealed record MxClass(string Name, Guid ProductClassId, Guid ShimClassId, string ProgId, ClassView View, bool IsControl);

/// <summary>How one class is connected right now.</summary>
/// <param name="Class">The class.</param>
/// <param name="ProductInstalled">True when MX Component's own class is registered.</param>
/// <param name="Redirected">True when programs asking for the product's class get VirtualVision's.</param>
/// <param name="ShimPath">The DLL VirtualVision's class loads, or null.</param>
/// <param name="OtherRedirect">A redirect to something else, which install will not overwrite.</param>
public sealed record MxClassStatus(MxClass Class, bool ProductInstalled, bool Redirected, string? ShimPath, Guid? OtherRedirect);

/// <summary>
/// Points MX Component's classes at VirtualVision's replacement with TreatAs keys, and takes them back out. Nothing of the
/// product is changed or deleted: removing the TreatAs key restores it exactly.
/// </summary>
public sealed class MxShimInstaller
{
    /// <summary>The DLL's file name, the same for both architectures.</summary>
    public const string DllName = "VirtualVision.MxShim.dll";

    /// <summary>Marks keys this installer created, so uninstall never removes the product's own keys.</summary>
    public const string Marker = "VirtualVisionMxShim";

    // OLEMISC_INVISIBLEATRUNTIME | RECOMPOSEONRESIZE | CANTLINKINSIDE | INSIDEOUT | ACTIVATEWHENVISIBLE | SETCLIENTSITEFIRST.
    private const int ControlMiscStatus = 0x20591;

    private readonly IClassRegistry _registry;

    /// <summary>Creates the installer.</summary>
    /// <param name="registry">The registry to change.</param>
    public MxShimInstaller(IClassRegistry registry)
    {
        _registry = registry;
    }

    /// <summary>The classes the replacement covers.</summary>
    public static IReadOnlyList<MxClass> Classes { get; } =
    [
        new("ActUtlType", new Guid("63885648-1785-41A4-82D5-C578D29E4DA8"), new Guid("D0F1B3A1-6C1E-4B7E-9A51-0B5C7E2A1101"), "ActUtlType.ActUtlType", ClassView.X86, true),
        new("ActProgType", new Guid("78703D55-4042-4046-845D-7BBE83FB2F44"), new Guid("D0F1B3A1-6C1E-4B7E-9A51-0B5C7E2A1102"), "ActProgType.ActProgType", ClassView.X86, true),
        new("ActUtlType64", new Guid("F0B1A112-BFCB-4DA3-9535-C296D69A17E0"), new Guid("D0F1B3A1-6C1E-4B7E-9A51-0B5C7E2A1103"), "ActUtlType64.ActUtlWrap", ClassView.X64, false),
        new("ActProgType64", new Guid("A6EBE2CA-37B5-47C8-937B-D04425AFF7DC"), new Guid("D0F1B3A1-6C1E-4B7E-9A51-0B5C7E2A1104"), "ActProgType64.ActProgWrap", ClassView.X64, false),
    ];

    private static string ClassKey(Guid id) => "CLSID\\" + id.ToString("B").ToUpperInvariant();

    /// <summary>Reports how each class is connected.</summary>
    /// <returns>One entry per class.</returns>
    public IReadOnlyList<MxClassStatus> Status()
    {
        var result = new List<MxClassStatus>();
        foreach (var mx in Classes)
        {
            // The product registers its 64-bit wrappers as 32-bit local servers, which 64-bit programs also see.
            var product = ClassKey(mx.ProductClassId);
            var installed = new[] { ClassView.X86, ClassView.X64 }.Any(view =>
                _registry.ExistsForCom(view, product + "\\InprocServer32") || _registry.ExistsForCom(view, product + "\\LocalServer32"));
            var treatAs = _registry.Get(mx.View, product + "\\TreatAs", null);
            Guid? redirect = Guid.TryParse(treatAs, out var parsed) ? parsed : null;
            result.Add(new MxClassStatus(
                mx,
                installed,
                redirect == mx.ShimClassId,
                _registry.Get(mx.View, ClassKey(mx.ShimClassId) + "\\InprocServer32", null),
                redirect is { } other && other != mx.ShimClassId ? other : null));
        }

        return result;
    }

    /// <summary>Registers the replacement and redirects the product's classes to it.</summary>
    /// <param name="dllX86">Full path of the 32-bit DLL.</param>
    /// <param name="dllX64">Full path of the 64-bit DLL.</param>
    /// <returns>Problems that stopped the install; empty on success. Nothing is changed when there are problems.</returns>
    public IReadOnlyList<string> Install(string dllX86, string dllX64)
    {
        var problems = Status()
            .Where(s => s.OtherRedirect is not null)
            .Select(s => $"{s.Class.Name}은(는) 이미 다른 클래스({s.OtherRedirect:B})로 연결되어 있어 덮어쓰지 않습니다.")
            .ToList();
        if (problems.Count > 0)
        {
            return problems;
        }

        foreach (var mx in Classes)
        {
            var shim = ClassKey(mx.ShimClassId);
            _registry.Set(mx.View, shim, null, $"VirtualVision MX Component replacement ({mx.Name})");
            _registry.Set(mx.View, shim + "\\InprocServer32", null, mx.View == ClassView.X86 ? dllX86 : dllX64);
            _registry.Set(mx.View, shim + "\\InprocServer32", "ThreadingModel", "Both");
            if (mx.IsControl)
            {
                _registry.Set(mx.View, shim + "\\Control", null, string.Empty);
                _registry.Set(mx.View, shim + "\\MiscStatus", null, ControlMiscStatus.ToString(CultureInfo.InvariantCulture));
            }

            // Without the product the class key does not exist; mark it so uninstall removes it too.
            var product = ClassKey(mx.ProductClassId);
            if (!_registry.Exists(mx.View, product))
            {
                _registry.Set(mx.View, product, Marker, "1");
            }

            _registry.Set(mx.View, product + "\\TreatAs", null, mx.ShimClassId.ToString("B").ToUpperInvariant());

            // Scripts and VBA create the control by ProgID. Only add one when the product has not.
            if (!_registry.ExistsForCom(mx.View, mx.ProgId))
            {
                _registry.Set(mx.View, mx.ProgId, Marker, "1");
                _registry.Set(mx.View, mx.ProgId + "\\CLSID", null, mx.ProductClassId.ToString("B").ToUpperInvariant());
            }
        }

        return [];
    }

    /// <summary>Removes the redirects and VirtualVision's classes. The product's own registration is left exactly as it was.</summary>
    public void Uninstall()
    {
        foreach (var mx in Classes)
        {
            var product = ClassKey(mx.ProductClassId);
            if (Guid.TryParse(_registry.Get(mx.View, product + "\\TreatAs", null), out var redirect) && redirect == mx.ShimClassId)
            {
                _registry.Delete(mx.View, product + "\\TreatAs");
            }

            if (_registry.Get(mx.View, product, Marker) is not null)
            {
                _registry.Delete(mx.View, product);
            }

            if (_registry.Get(mx.View, mx.ProgId, Marker) is not null)
            {
                _registry.Delete(mx.View, mx.ProgId);
            }

            _registry.Delete(mx.View, ClassKey(mx.ShimClassId));
        }
    }

    /// <summary>Writes the routing file the DLL reads: where the virtual PLC listens, per station when needed.</summary>
    /// <param name="path">Path of mxshim.ini.</param>
    /// <param name="endpoint">Default "host:port".</param>
    /// <param name="stations">Logical station number to "host:port". When given, other stations fail to open, as on a real PC.</param>
    public static void WriteSettings(string path, string endpoint, IReadOnlyDictionary<int, string> stations)
    {
        ValidateEndpoint(endpoint);
        var text = new StringBuilder()
            .AppendLine("; VirtualVision MX Component replacement. Programs reach the virtual PLC listed here.")
            .AppendLine("[default]")
            .AppendLine("endpoint=" + endpoint);
        if (stations.Count > 0)
        {
            text.AppendLine().AppendLine("[station]");
            foreach (var (station, target) in stations.OrderBy(s => s.Key))
            {
                ValidateEndpoint(target);
                text.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{station}={target}"));
            }
        }

        // GetPrivateProfileString reads UTF-16 with a byte order mark, or the ANSI code page. ASCII is enough here.
        File.WriteAllText(path, text.ToString(), Encoding.ASCII);
    }

    private static void ValidateEndpoint(string endpoint)
    {
        var colon = endpoint.LastIndexOf(':');
        if (colon <= 0 || !int.TryParse(endpoint[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535
            || endpoint.Any(c => c > 127))
        {
            throw new ArgumentException($"'{endpoint}'은(는) host:port 형식이 아닙니다. 예: 127.0.0.1:5000");
        }
    }
}

/// <summary>The real registry: per user (no administrator rights), or for all users.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsClassRegistry : IClassRegistry
{
    private readonly RegistryHive _hive;

    /// <summary>Creates the registry access.</summary>
    /// <param name="allUsers">True for HKEY_LOCAL_MACHINE, which elevated programs also see. Needs administrator rights.</param>
    public WindowsClassRegistry(bool allUsers)
    {
        _hive = allUsers ? RegistryHive.LocalMachine : RegistryHive.CurrentUser;
    }

    private RegistryKey Base(ClassView view) =>
        RegistryKey.OpenBaseKey(_hive, view == ClassView.X86 ? RegistryView.Registry32 : RegistryView.Registry64);

    private static string Full(string key) => "Software\\Classes\\" + key;

    /// <inheritdoc />
    public string? Get(ClassView view, string key, string? name)
    {
        using var root = Base(view);
        using var found = root.OpenSubKey(Full(key));
        return found?.GetValue(name ?? string.Empty) as string;
    }

    /// <inheritdoc />
    public void Set(ClassView view, string key, string? name, string value)
    {
        using var root = Base(view);
        using var created = root.CreateSubKey(Full(key), writable: true);
        created.SetValue(name ?? string.Empty, value, RegistryValueKind.String);
    }

    /// <inheritdoc />
    public bool Exists(ClassView view, string key)
    {
        using var root = Base(view);
        using var found = root.OpenSubKey(Full(key));
        return found is not null;
    }

    /// <inheritdoc />
    public bool ExistsForCom(ClassView view, string key)
    {
        if (Exists(view, key))
        {
            return true;
        }

        if (_hive != RegistryHive.CurrentUser)
        {
            return false;
        }

        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view == ClassView.X86 ? RegistryView.Registry32 : RegistryView.Registry64);
        using var found = machine.OpenSubKey(Full(key));
        return found is not null;
    }

    /// <inheritdoc />
    public void Delete(ClassView view, string key)
    {
        using var root = Base(view);
        root.DeleteSubKeyTree(Full(key), throwOnMissingSubKey: false);
    }
}
