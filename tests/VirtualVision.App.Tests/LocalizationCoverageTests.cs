using System.Text.RegularExpressions;
using VirtualVision.Infrastructure.Plugins;
using VirtualVision.Drivers;
using VirtualVision.Infrastructure.Localization;
using Xunit;

namespace VirtualVision.App.Tests;

/// <summary>Keeps the English screen complete: every text shown through Loc has an English entry that fits it.</summary>
public sealed partial class LocalizationCoverageTests
{
    private static readonly string Root = FindRoot();

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory!.FullName, "VirtualVision.sln")))
        {
            directory = directory.Parent;
        }

        return directory.FullName;
    }

    private static IEnumerable<string> Sources(string directory, string pattern)
    {
        var bin = Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar;
        var obj = Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar;
        return Directory.EnumerateFiles(Path.Combine(Root, directory), pattern, SearchOption.AllDirectories)
            .Where(f => !f.Contains(bin, StringComparison.Ordinal) && !f.Contains(obj, StringComparison.Ordinal));
    }

    private static string Unescape(string text) => text.Replace("\\n", "\n", StringComparison.Ordinal).Replace("\\\"", "\"", StringComparison.Ordinal);

    [GeneratedRegex("Loc\\.[TF]\\(\"((?:[^\"\\\\]|\\\\.)*)\"[,)]")]
    private static partial Regex CodeKey();

    [GeneratedRegex("\\{l:T '([^']*)'\\}")]
    private static partial Regex XamlKey();

    [GeneratedRegex("[가-힣]")]
    private static partial Regex Hangul();

    [GeneratedRegex("\\{(\\d+)(?:[,:][^}]*)?\\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex("new (?:ManualCommand|ManualParameter)\\(\"[^\"]*\", \"([^\"]*)\"")]
    private static partial Regex ManualName();

    private static IEnumerable<string> UsedKeys()
    {
        foreach (var file in Sources("src", "*.cs"))
        {
            foreach (Match match in CodeKey().Matches(File.ReadAllText(file)))
            {
                yield return Unescape(match.Groups[1].Value);
            }
        }

        foreach (var file in Sources("src", "*.xaml"))
        {
            foreach (Match match in XamlKey().Matches(File.ReadAllText(file)))
            {
                yield return match.Groups[1].Value.Replace("&amp;", "&", StringComparison.Ordinal);
            }
        }
    }

    private static string Report(string heading, IEnumerable<string> items) => heading + "\n" + string.Join("\n", items);

    [Fact]
    public void EveryTextShownThroughLoc_HasEnglish()
    {
        var missing = UsedKeys().Where(k => Hangul().IsMatch(k) && !Loc.EnglishEntries.ContainsKey(k)).Distinct().ToList();

        Assert.True(missing.Count == 0, Report("Add to Localization/en.json:", missing));
    }

    [Fact]
    public void EnglishText_HasTheSamePlaceholders_AndNoKorean()
    {
        static IEnumerable<string> Holes(string text) => Placeholder().Matches(text).Select(m => m.Value).Order(StringComparer.Ordinal);

        var wrong = Loc.EnglishEntries
            .Where(e => Hangul().IsMatch(e.Value) || !Holes(e.Key).SequenceEqual(Holes(e.Value)))
            .Select(e => e.Key)
            .ToList();
        var wrongMessages = Loc.MessageEntries
            .Where(e => Hangul().IsMatch(e.Value) || !Holes(e.Key).SequenceEqual(Holes(e.Value)))
            .Select(e => e.Key)
            .ToList();

        Assert.True(wrong.Count == 0, Report("Fix in Localization/en.json:", wrong));
        Assert.True(wrongMessages.Count == 0, Report("Fix in Localization/en.messages.json:", wrongMessages));
    }

    // A message pattern numbered {0} and {2} without {1} cannot fill its arguments, so it would never be used.
    [Fact]
    public void MessagePatterns_AreNumberedFromZeroWithoutGaps()
    {
        var gapped = Loc.MessageEntries.Keys.Where(k => !Loc.HasContiguousPlaceholders(k)).ToList();

        Assert.True(gapped.Count == 0, Report("Renumber in Localization/en.messages.json:", gapped));
    }

    // The screen must not show Korean in English mode, so every Korean text in the app goes through Loc. Text that goes
    // into the simulation trace is the exception, marked NoLoc: the trace must be identical in every language.
    [Fact]
    public void AppScreens_HaveNoUntranslatedKorean()
    {
        var untranslated = Sources(Path.Combine("src", "VirtualVision.App.Wpf"), "*.*")
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".xaml", StringComparison.Ordinal))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (File: Path.GetFileName(f), Line: i + 1, Text: line.Trim())))
            .Where(l => Hangul().IsMatch(l.Text)
                && !l.Text.StartsWith("//", StringComparison.Ordinal)
                && !l.Text.StartsWith("<!--", StringComparison.Ordinal)
                && !l.Text.Contains("Loc.", StringComparison.Ordinal)
                && !l.Text.Contains("{l:T", StringComparison.Ordinal)
                && !l.Text.Contains("NoLoc", StringComparison.Ordinal))
            .Select(l => $"{l.File}:{l.Line}: {l.Text}")
            .ToList();

        Assert.True(untranslated.Count == 0, Report("Wrap in Loc.T/Loc.F or {l:T '...'}:", untranslated));
    }

    // Plugins name their types and manual commands in Korean; the app translates them when it shows them.
    [Fact]
    public void PluginTypeNames_HaveEnglish()
    {
        var registry = new DriverRegistry([new ModbusPlcDriver(), new VirtualMotionDriver(), new VirtualCameraDriver(), new VirtualIoDriver(), new GenericTcpDriver(), new StaticEquipmentDriver()]);

        var missing = registry.DeviceTypes.Select(t => t.DisplayName).Where(n => Hangul().IsMatch(n) && !Loc.EnglishEntries.ContainsKey(n)).ToList();

        Assert.Empty(missing);
    }

    [Fact]
    public void PluginManualCommandNames_HaveEnglish()
    {
        var missing = Sources("plugins", "*.cs")
            .SelectMany(f => ManualName().Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value))
            .Where(n => Hangul().IsMatch(n) && !Loc.EnglishEntries.ContainsKey(n))
            .Distinct()
            .ToList();

        Assert.True(missing.Count == 0, Report("Add to Localization/en.json:", missing));
    }
}
