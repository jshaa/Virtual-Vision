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

    /// <summary>
    /// Translates finished Korean text for display, such as a scenario failure reason or a device's message. Such text is
    /// recorded in the simulation trace and must stay Korean there, so it is translated only where it is shown: the text is
    /// matched against the Korean patterns in the English table (<c>"{0}: 제한 시간 {1}ms 초과"</c>), and the parts it
    /// fills in are translated the same way. Text that matches nothing is shown as it is.
    /// </summary>
    /// <param name="text">The finished Korean text.</param>
    /// <returns>The text in the current language.</returns>
    public static string TranslateText(string? text)
    {
        if (string.IsNullOrEmpty(text) || Language != English || !ContainsHangul(text))
        {
            return text ?? string.Empty;
        }

        if (EnglishTable.Value.TryGetValue(text, out var english))
        {
            return english;
        }

        foreach (var (pattern, format) in Patterns.Value)
        {
            var match = pattern.Match(text);
            if (match.Success)
            {
                var args = new object?[match.Groups.Count - 1];
                for (var i = 1; i < match.Groups.Count; i++)
                {
                    var index = int.Parse(pattern.GroupNameFromNumber(i)[1..], CultureInfo.InvariantCulture);
                    args[index] = TranslateText(match.Groups[i].Value);
                }

                // The filled-in parts are text now, so number formats in the pattern simply do not apply.
                return string.Format(CultureInfo.InvariantCulture, format, args);
            }
        }

        return text;
    }

    private static readonly Lazy<IReadOnlyList<(System.Text.RegularExpressions.Regex Pattern, string Format)>> Patterns = new(BuildPatterns);

    private static bool ContainsHangul(string text)
    {
        foreach (var c in text)
        {
            if (c is >= '가' and <= '힣')
            {
                return true;
            }
        }

        return false;
    }

    private static List<(System.Text.RegularExpressions.Regex, string)> BuildPatterns()
    {
        var placeholder = new System.Text.RegularExpressions.Regex(@"\{(\d+)(?:[,:][^}]*)?\}");
        var patterns = new List<(System.Text.RegularExpressions.Regex Pattern, string Format, int Literal)>();
        foreach (var (korean, english) in EnglishTable.Value)
        {
            var holes = placeholder.Matches(korean);
            if (holes.Count == 0 || holes.Select(h => h.Groups[1].Value).Distinct().Count() != holes.Count)
            {
                continue;
            }

            var regex = new System.Text.StringBuilder("^");
            var last = 0;
            foreach (System.Text.RegularExpressions.Match hole in holes)
            {
                regex.Append(System.Text.RegularExpressions.Regex.Escape(korean[last..hole.Index]));
                regex.Append("(?<p").Append(hole.Groups[1].Value).Append(">.*?)");
                last = hole.Index + hole.Length;
            }

            regex.Append(System.Text.RegularExpressions.Regex.Escape(korean[last..])).Append('$');
            var literal = korean.Length - holes.Sum(h => h.Length);
            patterns.Add((new System.Text.RegularExpressions.Regex(regex.ToString(), System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.CultureInvariant), english, literal));
        }

        // The most specific pattern wins: "{0}: 제한 시간 {1}ms 초과" before a bare "{0}: {1}".
        return patterns.OrderByDescending(p => p.Literal).Select(p => (p.Pattern, p.Format)).ToList();
    }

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
