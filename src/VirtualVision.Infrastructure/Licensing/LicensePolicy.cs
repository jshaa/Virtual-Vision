namespace VirtualVision.Infrastructure.Licensing;

/// <summary>
/// Names of licensable features. A license lists the ones it grants; a plugin names the one it needs in its manifest
/// (<c>requiredLicenseFeature</c>). Nothing in the product is gated yet, because the sales model is not decided: these
/// are the names to use once it is, so licenses issued now stay valid.
/// </summary>
public static class ProductFeatures
{
    /// <summary>Running simulations in the application and with <c>vv run</c>, <c>vv soak</c> and <c>vv serve</c>.</summary>
    public const string Simulation = "simulation";

    /// <summary>The gRPC API for external programs.</summary>
    public const string ExternalPrograms = "external-programs";

    /// <summary>Connecting MX Component programs with <c>vv mx</c>.</summary>
    public const string MxComponent = "mx-component";

    /// <summary>Importing STEP and IGES files.</summary>
    public const string CadImport = "cad-import";

    /// <summary>All of the above, for listing in a license.</summary>
    public static IReadOnlyList<string> All { get; } = [Simulation, ExternalPrograms, MxComponent, CadImport];
}

/// <summary>
/// Decides what a license state allows. Kept apart from reading and verifying license files, so the sales model (perpetual,
/// subscription, editions) can be decided later by swapping the policy, without touching verification or the callers.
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
/// The policy while the sales model is undecided: without a license everything is available as an evaluation; with a
/// valid license only what it lists; an expired or broken license allows nothing, so a problem is noticed rather than
/// silently ignored. A test build's own time limit is separate (see <see cref="TestBuildPolicy"/>).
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
