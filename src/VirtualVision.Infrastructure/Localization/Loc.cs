using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace VirtualVision.Infrastructure.Localization;

/// <summary>
/// Korean and English text. The Korean wording in the source is the key, so the code stays readable and anything not
/// yet translated simply shows in Korean instead of failing. English lives in <c>Localization/en.json</c>.
/// </summary>
/// <remarks>
/// Never pass text through here that goes into the simulation trace (engine events, scenario results): the trace hash
/// must be identical in every language, or the same seed would no longer reproduce the same run.
/// </remarks>
public static class Loc
{
    /// <summary>Korean, the language of the source text.</summary>
    public const string Korean = "ko";

    /// <summary>English.</summary>
    public const string English = "en";

    /// <summary>The setting value that follows the Windows display language.</summary>
    public const string Automatic = "auto";

    private static readonly Lazy<IReadOnlyDictionary<string, string>> EnglishTable = new(LoadEnglish);
    private static readonly AsyncLocal<string?> Scoped = new();
    private static string _language = Korean;

    /// <summary>The language in effect.</summary>
    public static string Language => Scoped.Value ?? _language;

    /// <summary>All English text by its Korean key. For tests that check every key is translated.</summary>
    public static IReadOnlyDictionary<string, string> EnglishEntries => EnglishTable.Value;

    /// <summary>Sets the language for the whole process. Call once at startup, before any window is created.</summary>
    /// <param name="language"><see cref="Korean"/> or <see cref="English"/>. Anything else means Korean.</param>
    public static void Use(string language) => _language = Normalize(language);

    /// <summary>Uses a language for the current async flow only, so tests can check English while others run in Korean.</summary>
    /// <param name="language">The language.</param>
    /// <returns>Restores the previous language when disposed.</returns>
    public static IDisposable Scope(string language)
    {
        var previous = Scoped.Value;
        Scoped.Value = Normalize(language);
        return new Restore(() => Scoped.Value = previous);
    }

    /// <summary>Works out the language from the user's setting.</summary>
    /// <param name="setting">ko, en, auto or null.</param>
    /// <param name="uiCulture">The Windows display language, used for auto.</param>
    /// <returns><see cref="Korean"/> or <see cref="English"/>.</returns>
    public static string Resolve(string? setting, CultureInfo uiCulture)
    {
        ArgumentNullException.ThrowIfNull(uiCulture);
        return setting?.Trim().ToLowerInvariant() switch
        {
            Korean => Korean,
            English => English,

            // Korean Windows gets Korean; every other language gets English, the better guess for a foreign tester.
            _ => uiCulture.TwoLetterISOLanguageName == Korean ? Korean : English,
        };
    }

    /// <summary>Translates text.</summary>
    /// <param name="korean">The Korean text.</param>
    /// <returns>The text in the current language.</returns>
    public static string T(string korean)
    {
        ArgumentNullException.ThrowIfNull(korean);
        return Language == English && EnglishTable.Value.TryGetValue(korean, out var english) ? english : korean;
    }

    /// <summary>Translates a composite format string, then fills it in. Numbers and dates use the invariant culture.</summary>
    /// <param name="koreanFormat">The Korean format string, such as "디바이스 {0}개".</param>
    /// <param name="args">The values.</param>
    /// <returns>The formatted text in the current language.</returns>
    public static string F(string koreanFormat, params object?[] args) =>
        string.Format(CultureInfo.InvariantCulture, T(koreanFormat), args);

    private static string Normalize(string language) =>
        string.Equals(language, English, StringComparison.OrdinalIgnoreCase) ? English : Korean;

    private static IReadOnlyDictionary<string, string> LoadEnglish()
    {
        using var stream = typeof(Loc).Assembly.GetManifestResourceStream("VirtualVision.Localization.en.json")
            ?? throw new InvalidOperationException("The English text resource is missing from the build.");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? [];
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}
