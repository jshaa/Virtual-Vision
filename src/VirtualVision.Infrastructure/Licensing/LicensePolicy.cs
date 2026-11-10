using VirtualVision.Infrastructure.Hosting;

namespace VirtualVision.Infrastructure.Licensing;

/// <summary>
/// Names of licensable features. A license lists the ones it grants; a plugin names the one it needs in its manifest
/// (<c>requiredLicenseFeature</c>). Sold builds give everyone <see cref="Free"/> and the rest only with a license.
/// </summary>
public static class ProductFeatures
{
    /// <summary>Running simulations in the application.</summary>
    public const string Simulation = "simulation";

    /// <summary>The gRPC API for external programs.</summary>
    public const string ExternalPrograms = "external-programs";

    /// <summary>Connecting MX Component programs with <c>vv mx</c>.</summary>
    public const string MxComponent = "mx-component";

    /// <summary>Importing STEP and IGES files.</summary>
    public const string CadImport = "cad-import";

    /// <summary>Running without the screen with <c>vv run</c>, <c>vv soak</c> and <c>vv serve</c>: automated regression tests and CI.</summary>
    public const string Headless = "headless";

    /// <summary>More virtual devices in one run than the free edition allows.</summary>
    public const string UnlimitedDevices = "unlimited-devices";

    /// <summary>More external programs connected at once than the free edition allows.</summary>
    public const string MultipleClients = "multiple-clients";

    /// <summary>Every feature, for listing in a license.</summary>
    public static IReadOnlyList<string> All { get; } = [Simulation, ExternalPrograms, MxComponent, CadImport, Headless, UnlimitedDevices, MultipleClients];

    /// <summary>What a sold build allows without a license.</summary>
    public static IReadOnlyList<string> Free { get; } = [Simulation, ExternalPrograms, CadImport];
}

/// <summary>
/// Decides what a license state allows. Kept apart from reading and verifying license files, so the sales model can change
/// by swapping the policy, without touching verification or the callers.
/// </summary>
public interface ILicensePolicy
{
    /// <summary>Asks whether a feature may be used.</summary>
    /// <param name="license">The verified license state.</param>
    /// <param name="feature">The feature name, see <see cref="ProductFeatures"/>.</param>
    /// <returns>True when it may be used.</returns>
    bool Allows(LicenseInfo license, string feature);
}

/// <summary>
/// The policy of development and test builds: without a license everything is available, so testers try the whole
/// product; with a valid license only what it lists; an expired or broken license allows nothing, so a problem is
/// noticed rather than silently ignored. A test build's own time limit is separate (see <see cref="TestBuildPolicy"/>).
/// </summary>
public sealed class EvaluationFirstPolicy : ILicensePolicy
{
    /// <summary>The single instance.</summary>
    public static EvaluationFirstPolicy Instance { get; } = new();

    /// <inheritdoc />
    public bool Allows(LicenseInfo license, string feature)
    {
        ArgumentNullException.ThrowIfNull(license);
        return license.Status switch
        {
            LicenseStatus.Evaluation => true,
            LicenseStatus.Licensed => license.Payload!.Features.Contains(feature, StringComparer.OrdinalIgnoreCase),
            _ => false,
        };
    }
}

/// <summary>
/// The policy of sold builds: everyone gets the free edition, and a valid license adds what it lists. A license that has
/// ended, is broken or does not cover this version falls back to the free edition, so work never stops; the reason is
/// shown to the user.
/// </summary>
public sealed class FreeEditionPolicy : ILicensePolicy
{
    /// <summary>The single instance.</summary>
    public static FreeEditionPolicy Instance { get; } = new();

    /// <inheritdoc />
    public bool Allows(LicenseInfo license, string feature)
    {
        ArgumentNullException.ThrowIfNull(license);
        return ProductFeatures.Free.Contains(feature, StringComparer.OrdinalIgnoreCase)
            || (license.Status == LicenseStatus.Licensed && license.Payload!.Features.Contains(feature, StringComparer.OrdinalIgnoreCase));
    }
}

/// <summary>Picks the policy for a build.</summary>
public static class LicensePolicies
{
    /// <summary>The free edition for sold builds; everything for development and test builds.</summary>
    /// <param name="product">The build.</param>
    /// <returns>The policy.</returns>
    public static ILicensePolicy For(ProductInfo product)
    {
        ArgumentNullException.ThrowIfNull(product);
        return product.IsSoldBuild ? FreeEditionPolicy.Instance : EvaluationFirstPolicy.Instance;
    }
}
