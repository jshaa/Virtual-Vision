using System.Security.Cryptography;
using System.Text;
using VirtualVision.Infrastructure.Hosting;

namespace VirtualVision.Infrastructure.Licensing;

/// <summary>
/// Decides whether the user must accept the terms of use before starting. Builds given to others (test and release
/// channels) ask once per version of the terms text: changing the text asks again. Developer builds never ask.
/// </summary>
public static class TermsGate
{
    /// <summary>Identifies a version of the terms text, for recording what was accepted.</summary>
    /// <param name="termsText">The terms, as shown.</param>
    /// <returns>A short fingerprint of the text, ignoring line ending differences.</returns>
    public static string Fingerprint(string termsText)
    {
        ArgumentNullException.ThrowIfNull(termsText);
        var normalized = termsText.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..16];
    }

    /// <summary>Asks whether the terms must be shown.</summary>
    /// <param name="product">The build.</param>
    /// <param name="termsText">The terms, or null when the build ships none.</param>
    /// <param name="accepted">The fingerprint recorded at the last acceptance, or null.</param>
    /// <returns>True when the terms must be shown and accepted before starting.</returns>
    public static bool MustAsk(ProductInfo product, string? termsText, string? accepted)
    {
        ArgumentNullException.ThrowIfNull(product);
        if (string.Equals(product.Channel, ProductInfo.DevChannel, StringComparison.OrdinalIgnoreCase) || termsText is null)
        {
            return false;
        }

        return !string.Equals(accepted, Fingerprint(termsText), StringComparison.Ordinal);
    }
}
