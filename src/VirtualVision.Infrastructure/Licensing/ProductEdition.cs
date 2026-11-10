using VirtualVision.Infrastructure.Hosting;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.Infrastructure.Licensing;

/// <summary>
/// What this copy may do, in one place: its edition's name and limits, and the message to show when a limit is reached.
/// Sold builds run as the free edition until a license adds features; development and test builds are not limited.
/// </summary>
public sealed class ProductEdition
{
    /// <summary>Virtual devices one run may have in the free edition. The bundled samples stay within it.</summary>
    public const int FreeMaxDevices = 5;

    /// <summary>External programs connected over gRPC at once in the free edition.</summary>
    public const int FreeMaxExternalPrograms = 1;

    private readonly ProductInfo _product;
    private readonly ILicenseService _license;

    private ProductEdition(ProductInfo product, ILicenseService license)
    {
        _product = product;
        _license = license;
    }

    /// <summary>The edition's name, for the title bar and the about window.</summary>
    public string Name => !_product.IsSoldBuild
        ? _license.Current.DisplayText
        : IsFree ? Loc.T("무료판") : _license.Current.Payload!.Edition;

    /// <summary>True when a sold build runs without a license that applies to it.</summary>
    public bool IsFree => _product.IsSoldBuild && _license.Current.Status != LicenseStatus.Licensed;

    /// <summary>
    /// Why an installed license does not apply (ended, broken, for another PC or an older version), followed by what
    /// happens instead; or null when there is nothing to tell.
    /// </summary>
    public string? LicenseProblem => _license.Current.Status is LicenseStatus.Expired or LicenseStatus.Invalid or LicenseStatus.UpdatesEnded
        ? _product.IsSoldBuild ? _license.Current.Message + " " + Loc.T("무료판으로 실행합니다.") : _license.Current.Message
        : null;

    /// <summary>The most virtual devices one run may have.</summary>
    public int MaxDevices => Allows(ProductFeatures.UnlimitedDevices) ? int.MaxValue : FreeMaxDevices;

    /// <summary>The most external programs connected at once.</summary>
    public int MaxExternalPrograms => Allows(ProductFeatures.MultipleClients) ? int.MaxValue : FreeMaxExternalPrograms;

    /// <summary>Where to get a license, for messages: the purchase page, else the support contact, else a general hint.</summary>
    public string WhereToBuy => _product.PurchaseUrl ?? _product.SupportContact ?? Loc.T("VirtualVision 판매처");

    /// <summary>The edition of a build with its installed license.</summary>
    /// <param name="product">The build.</param>
    /// <param name="license">The license, checked with the build's policy (see <see cref="SignedLicenseService.ForProduct"/>).</param>
    /// <returns>The edition.</returns>
    public static ProductEdition For(ProductInfo product, ILicenseService license)
    {
        ArgumentNullException.ThrowIfNull(product);
        ArgumentNullException.ThrowIfNull(license);
        return new ProductEdition(product, license);
    }

    /// <summary>Asks whether a feature may be used.</summary>
    /// <param name="feature">The feature, see <see cref="ProductFeatures"/>.</param>
    /// <returns>True when it may be used.</returns>
    public bool Allows(string feature) => _license.HasFeature(feature);

    /// <summary>Checks a run against the device limit.</summary>
    /// <param name="deviceCount">The project's devices.</param>
    /// <returns>Why the run may not start, or null when it may.</returns>
    public string? CheckRun(int deviceCount) => deviceCount <= MaxDevices
        ? null
        : Loc.F("{0}에서는 장비를 {1}대까지 실행할 수 있습니다. 이 프로젝트에는 {2}대가 있습니다. 장비를 줄이거나 라이선스를 구입하세요: {3}", Name, MaxDevices, deviceCount, WhereToBuy);

    /// <summary>Checks a feature the user asked for.</summary>
    /// <param name="feature">The feature, see <see cref="ProductFeatures"/>.</param>
    /// <returns>Why it may not be used, or null when it may.</returns>
    public string? Check(string feature) => Allows(feature)
        ? null
        : Loc.F("{0}에서는 {1} 기능을 쓸 수 없습니다. 라이선스를 구입하세요: {2}", Name, Describe(feature), WhereToBuy);

    /// <summary>The edition and its limits, one item per line, for <c>vv license status</c> and the about window.</summary>
    public string Summary
    {
        get
        {
            string Limit(int value) => value == int.MaxValue ? Loc.T("제한 없음") : value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var lines = new List<string>
            {
                Loc.F("에디션: {0}", Name),
                Loc.F("실행할 수 있는 장비: {0}", Limit(MaxDevices)),
                Loc.F("동시에 연결할 수 있는 외부 프로그램: {0}", Limit(MaxExternalPrograms)),
                Loc.F("화면 없이 실행 (vv run, soak, serve): {0}", Allows(ProductFeatures.Headless) ? Loc.T("사용 가능") : Loc.T("사용 불가")),
                Loc.F("MX Component 연결 (vv mx): {0}", Allows(ProductFeatures.MxComponent) ? Loc.T("사용 가능") : Loc.T("사용 불가")),
            };
            if (_license.Current.Payload?.UpdatesUntilUtc is { } updates)
            {
                lines.Add(Loc.F("업데이트 기간: {0:yyyy-MM-dd}까지", updates));
            }

            if (_license.Current.Payload?.ExpiresUtc is { } expires)
            {
                lines.Add(Loc.F("사용 기한: {0:yyyy-MM-dd}까지", expires));
            }

            return string.Join(Environment.NewLine, lines);
        }
    }

    private static string Describe(string feature) => feature switch
    {
        ProductFeatures.Headless => Loc.T("화면 없이 실행(vv run, vv soak, vv serve)"),
        ProductFeatures.MxComponent => Loc.T("MX Component 연결(vv mx)"),
        ProductFeatures.UnlimitedDevices => Loc.T("장비 수 제한 해제"),
        ProductFeatures.MultipleClients => Loc.T("여러 외부 프로그램 동시 연결"),
        ProductFeatures.CadImport => Loc.T("CAD 가져오기"),
        ProductFeatures.ExternalPrograms => Loc.T("외부 프로그램 연결"),
        _ => feature,
    };
}
