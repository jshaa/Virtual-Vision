using System.Globalization;
using VirtualVision.Application.Projects;
using VirtualVision.Application.Running;
using VirtualVision.Application.Scenarios;
using VirtualVision.Infrastructure.Localization;
using Xunit;

namespace VirtualVision.Application.Tests;

public sealed class LocalizationTests
{
    private static string RunSample(string language)
    {
        using var scope = Loc.Scope(language);
        var projectPath = ScenarioTests.SamplePath("line-a.vvproj");
        var project = ProjectStore.Load(projectPath);
        var scenario = ScenarioDefinition.Load(ScenarioTests.SamplePath("pick-and-place.scenario.json"));
        var session = SimulationSession.Create(project, ScenarioTests.Registry(), 7, Path.GetDirectoryName(projectPath));
        try
        {
            return session.RunToCompletion(scenario, 20).TraceHash;
        }
        finally
        {
            session.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    // The trace hash covers event text. If translated text reached it, the same seed would replay differently per language.
    [Fact]
    public void SameSeed_GivesTheSameTrace_InEveryLanguage()
    {
        Assert.Equal(RunSample(Loc.Korean), RunSample(Loc.English));
    }

    [Theory]
    [InlineData(null, "ko-KR", "ko")]
    [InlineData("auto", "en-US", "en")]
    [InlineData("auto", "ja-JP", "en")]
    [InlineData("ko", "en-US", "ko")]
    [InlineData("EN", "ko-KR", "en")]
    public void Language_FollowsTheSetting_OrWindowsWhenAutomatic(string? setting, string culture, string expected)
    {
        Assert.Equal(expected, Loc.Resolve(setting, CultureInfo.GetCultureInfo(culture)));
    }

    [Fact]
    public void English_TranslatesAndFormatsWithTheInvariantCulture()
    {
        using var scope = Loc.Scope(Loc.English);

        Assert.Equal("Device 'cam': x", Loc.F("디바이스 '{0}': {1}", "cam", "x"));
        Assert.Equal("The longest side is 1234.5 mm. Check that the unit is not m or inch.", Loc.F("가장 긴 변이 {0:0.###} mm입니다. 단위가 m나 inch가 아닌지 확인하세요.", 1234.5));
    }

    [Fact]
    public void UntranslatedText_ShowsInKorean_RatherThanFailing()
    {
        using var scope = Loc.Scope(Loc.English);

        Assert.Equal("번역이 없는 문장", Loc.T("번역이 없는 문장"));
    }

    [Fact]
    public void Korean_IsTheDefault_AndScopesDoNotLeak()
    {
        using (Loc.Scope(Loc.English))
        {
            Assert.Equal("Ready", Loc.T("준비"));
        }

        Assert.Equal("준비", Loc.T("준비"));
    }

    [Fact]
    public void FileErrors_FollowTheLanguage()
    {
        var json = File.ReadAllText(ScenarioTests.SamplePath("line-a.vvproj")).Replace("vv.project/1", "vv.project/9", StringComparison.Ordinal);
        var path = Path.Combine(Directory.CreateTempSubdirectory("vv-loc").FullName, "future.vvproj");
        File.WriteAllText(path, json);

        using var scope = Loc.Scope(Loc.English);
        var error = Assert.Throws<DefinitionException>(() => ProjectStore.Load(path));

        Assert.StartsWith("This project file was made with a newer VirtualVision", error.Errors[0], StringComparison.Ordinal);
    }
}
