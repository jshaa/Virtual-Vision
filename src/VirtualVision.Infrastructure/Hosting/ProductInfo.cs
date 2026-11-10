using System.Globalization;
using System.Reflection;

namespace VirtualVision.Infrastructure.Hosting;

/// <summary>
/// Which build this is: version, commit, release channel and, for test builds, the date it stops working. Stamped at
/// build time (see Directory.Build.props) so a problem report can always be matched to the exact build.
/// </summary>
/// <param name="Version">The semantic version, such as 0.1.0-test.12.</param>
/// <param name="Commit">The source commit, or null when built outside a repository.</param>
/// <param name="Channel">dev for local builds, test for builds given to outside testers, release for sale.</param>
/// <param name="BuildDate">The UTC build date. Null for dev builds, which carry no date so they stay reproducible.</param>
/// <param name="TestExpires">The last UTC day a test build may be used. Null when it does not expire.</param>
public sealed record ProductInfo(string Version, string? Commit, string Channel, DateOnly? BuildDate, DateOnly? TestExpires)
{
    /// <summary>The channel of local developer builds.</summary>
    public const string DevChannel = "dev";

    /// <summary>The channel of builds given to outside testers.</summary>
    public const string TestChannel = "test";

    /// <summary>The channel of builds for sale: free without a license, more with one.</summary>
    public const string ReleaseChannel = "release";

    /// <summary>This build.</summary>
    public static ProductInfo Current { get; } = FromAssembly(typeof(ProductInfo).Assembly);

    /// <summary>Where testers send problem reports: an e-mail address or web page, or null when none was given at build time.</summary>
    public string? SupportContact { get; init; }

    /// <summary>The https address of the update feed (see UpdateChecker), or null when none was given at build time.</summary>
    public string? UpdateUrl { get; init; }

    /// <summary>Where a license is bought: a web page or e-mail address, or null when none was given at build time.</summary>
    public string? PurchaseUrl { get; init; }

    /// <summary>True for builds given to outside testers.</summary>
    public bool IsTestBuild => string.Equals(Channel, TestChannel, StringComparison.OrdinalIgnoreCase);

    /// <summary>True for builds for sale, which run as the free edition without a license. Anything not dev or test is.</summary>
    public bool IsSoldBuild => !IsTestBuild && !string.Equals(Channel, DevChannel, StringComparison.OrdinalIgnoreCase);

    /// <summary>The first 7 characters of the commit, or null.</summary>
    public string? ShortCommit => Commit is { Length: > 7 } c ? c[..7] : Commit;

    /// <summary>The version with its commit, for logs, reports and the about window. Example: 0.1.0-test.12 (c22aa06).</summary>
    public string DisplayVersion => ShortCommit is null ? Version : $"{Version} ({ShortCommit})";

    /// <summary>Reads the stamp from an assembly's attributes.</summary>
    /// <param name="assembly">The assembly built with the stamp.</param>
    /// <returns>The build information.</returns>
    public static ProductInfo FromAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var metadata = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Where(a => a.Value is not null)
            .GroupBy(a => a.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Last().Value!, StringComparer.Ordinal);
        return Parse(informational ?? assembly.GetName().Version?.ToString() ?? "0.0.0", metadata);
    }

    /// <summary>Builds the information from raw stamp values. Unreadable dates are ignored rather than failing startup.</summary>
    /// <param name="informationalVersion">The informational version, such as 0.1.0-test.12+commit.</param>
    /// <param name="metadata">The VvChannel, VvBuildDate, VvTestExpires and VvSupportContact values.</param>
    /// <returns>The build information.</returns>
    public static ProductInfo Parse(string informationalVersion, IReadOnlyDictionary<string, string> metadata)
    {
        ArgumentNullException.ThrowIfNull(informationalVersion);
        ArgumentNullException.ThrowIfNull(metadata);
        var plus = informationalVersion.IndexOf('+', StringComparison.Ordinal);
        var version = plus < 0 ? informationalVersion : informationalVersion[..plus];
        var commit = plus < 0 || plus == informationalVersion.Length - 1 ? null : informationalVersion[(plus + 1)..];
        var channel = metadata.TryGetValue("VvChannel", out var c) && !string.IsNullOrWhiteSpace(c) ? c.Trim() : DevChannel;
        return new ProductInfo(version, commit, channel, Date(metadata, "VvBuildDate"), Date(metadata, "VvTestExpires"))
        {
            SupportContact = metadata.TryGetValue("VvSupportContact", out var contact) && !string.IsNullOrWhiteSpace(contact) ? contact.Trim() : null,
            UpdateUrl = metadata.TryGetValue("VvUpdateUrl", out var feed) && !string.IsNullOrWhiteSpace(feed) ? feed.Trim() : null,
            PurchaseUrl = metadata.TryGetValue("VvPurchaseUrl", out var purchase) && !string.IsNullOrWhiteSpace(purchase) ? purchase.Trim() : null,
        };
    }

    private static DateOnly? Date(IReadOnlyDictionary<string, string> metadata, string key) =>
        metadata.TryGetValue(key, out var text) && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;
}
