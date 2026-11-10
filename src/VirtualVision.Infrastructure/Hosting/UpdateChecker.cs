using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.Infrastructure.Hosting;

/// <summary>What the update feed says about the newest build. The feed is a small JSON file at the address stamped into the build.</summary>
/// <param name="Latest">The newest version, such as 0.1.0-test.42.</param>
/// <param name="Download">Where to get it: a web page or file, https only.</param>
/// <param name="Notes">One line about what changed. Optional.</param>
public sealed record UpdateFeed(string Latest, string Download, string? Notes);

/// <summary>Where the build stands against the feed.</summary>
public enum UpdateState
{
    /// <summary>This build has no feed address.</summary>
    NotConfigured,

    /// <summary>This build is the newest.</summary>
    UpToDate,

    /// <summary>A newer build exists.</summary>
    Available,

    /// <summary>The feed could not be read.</summary>
    Failed,
}

/// <summary>The result of a check.</summary>
/// <param name="State">The outcome.</param>
/// <param name="Feed">The feed, when it was read.</param>
/// <param name="Message">Text to show the user.</param>
public sealed record UpdateCheck(UpdateState State, UpdateFeed? Feed, string Message);

/// <summary>
/// Checks for a newer build when the user asks. Never runs on its own: plants are often offline, and nothing is sent
/// except the request for the feed itself.
/// </summary>
public static class UpdateChecker
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    /// <summary>Reads the feed and compares it with this build.</summary>
    /// <param name="http">The HTTP client.</param>
    /// <param name="product">This build. Its <see cref="ProductInfo.UpdateUrl"/> names the feed.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The result. Never throws for network or feed problems.</returns>
    public static async Task<UpdateCheck> CheckAsync(HttpClient http, ProductInfo product, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(product);
        return await CheckCoreAsync(http, product, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>What to say when a build has no update address: who to ask depends on how the user got it.</summary>
    /// <param name="product">This build.</param>
    /// <returns>The message.</returns>
    public static string NotConfiguredMessage(ProductInfo product)
    {
        ArgumentNullException.ThrowIfNull(product);
        return product.IsSoldBuild
            ? Loc.T("이 빌드에는 새 버전 확인 주소가 없습니다. 새 버전은 VirtualVision 판매처에 문의하세요.")
            : Loc.T("이 빌드에는 새 버전 확인 주소가 없습니다. 새 버전은 테스트 버전을 전달한 담당자에게 문의하세요.");
    }

    private static async Task<UpdateCheck> CheckCoreAsync(HttpClient http, ProductInfo product, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(product);
        if (product.UpdateUrl is not { } address || !Uri.TryCreate(address, UriKind.Absolute, out var feedUri) || feedUri.Scheme != Uri.UriSchemeHttps)
        {
            return new UpdateCheck(UpdateState.NotConfigured, null, NotConfiguredMessage(product));
        }

        UpdateFeed? feed;
        try
        {
            feed = await http.GetFromJsonAsync<UpdateFeed>(feedUri, Options, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or NotSupportedException)
        {
            return new UpdateCheck(UpdateState.Failed, null, Loc.T("새 버전을 확인하지 못했습니다: ") + ex.Message);
        }

        if (feed is null || string.IsNullOrWhiteSpace(feed.Latest)
            || !Uri.TryCreate(feed.Download, UriKind.Absolute, out var download) || download.Scheme != Uri.UriSchemeHttps)
        {
            return new UpdateCheck(UpdateState.Failed, null, Loc.T("새 버전 정보의 형식이 올바르지 않습니다."));
        }

        return Compare(feed.Latest, product.Version) > 0
            ? new UpdateCheck(UpdateState.Available, feed, Loc.F("새 버전 {0}이(가) 있습니다 (지금 버전 {1}).", feed.Latest, product.Version) + (string.IsNullOrWhiteSpace(feed.Notes) ? string.Empty : "\n\n" + feed.Notes))
            : new UpdateCheck(UpdateState.UpToDate, feed, Loc.F("최신 버전입니다 ({0}).", product.Version));
    }

    /// <summary>
    /// Compares versions like 0.1.0-test.12: the numbers first, then a release before any pre-release of the same numbers,
    /// then the pre-release parts, numeric parts by value.
    /// </summary>
    /// <param name="a">One version.</param>
    /// <param name="b">The other.</param>
    /// <returns>Below zero when a is older, zero when equal, above zero when a is newer.</returns>
    public static int Compare(string a, string b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        var (coreA, preA) = Split(a);
        var (coreB, preB) = Split(b);
        for (var i = 0; i < Math.Max(coreA.Length, coreB.Length); i++)
        {
            var c = Number(coreA, i).CompareTo(Number(coreB, i));
            if (c != 0)
            {
                return c;
            }
        }

        if (preA.Length == 0 || preB.Length == 0)
        {
            return preB.Length.CompareTo(preA.Length) == 0 ? 0 : (preA.Length == 0 ? 1 : -1);
        }

        for (var i = 0; i < Math.Min(preA.Length, preB.Length); i++)
        {
            var numeric = long.TryParse(preA[i], NumberStyles.None, CultureInfo.InvariantCulture, out var x)
                & long.TryParse(preB[i], NumberStyles.None, CultureInfo.InvariantCulture, out var y);
            var c = numeric ? x.CompareTo(y) : string.CompareOrdinal(preA[i], preB[i]);
            if (c != 0)
            {
                return Math.Sign(c);
            }
        }

        return preA.Length.CompareTo(preB.Length);
    }

    private static (string[] Core, string[] Pre) Split(string version)
    {
        var withoutBuild = version.Split('+')[0].Trim();
        var dash = withoutBuild.IndexOf('-', StringComparison.Ordinal);
        var core = (dash < 0 ? withoutBuild : withoutBuild[..dash]).Split('.');
        var pre = dash < 0 ? [] : withoutBuild[(dash + 1)..].Split('.');
        return (core, pre);
    }

    private static long Number(string[] parts, int index) =>
        index < parts.Length && long.TryParse(parts[index], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
}
