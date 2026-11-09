using System.Text.Json.Nodes;
using VirtualVision.Application.Projects;
using VirtualVision.Application.Scenarios;
using Xunit;

namespace VirtualVision.Application.Tests;

/// <summary>Files made by earlier builds must keep opening, and files from later builds must say to update.</summary>
public sealed class FileFormatTests
{
    private static readonly Dictionary<int, Action<JsonObject>> NoUpgrades = [];

    private static string Format(string name) => Path.Combine(AppContext.BaseDirectory, "Formats", name);

    private static string Write(string name, string json)
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("vv-format").FullName, name);
        File.WriteAllText(path, json);
        return path;
    }

    // Frozen copies of every released format version. Never edit them: add a new file when the format changes.
    [Theory]
    [InlineData("project-v1.vvproj")]
    public void EveryReleasedProjectFormat_StillOpens(string file)
    {
        var project = ProjectStore.Load(Format(file));

        Assert.Equal(ProjectDefinition.CurrentSchema, project.Schema);
        Assert.NotEmpty(project.Devices);
    }

    [Theory]
    [InlineData("scenario-v1.json")]
    public void EveryReleasedScenarioFormat_StillOpens(string file)
    {
        var scenario = ScenarioDefinition.Load(Format(file));

        Assert.Equal(ScenarioDefinition.CurrentSchema, scenario.Schema);
        Assert.NotEmpty(scenario.Steps);
    }

    [Fact]
    public void ProjectFromALaterVersion_AsksToUpdate()
    {
        var json = File.ReadAllText(Format("project-v1.vvproj")).Replace("vv.project/1", "vv.project/7", StringComparison.Ordinal);

        var error = Assert.Throws<DefinitionException>(() => ProjectStore.Load(Write("future.vvproj", json)));

        Assert.Contains("업데이트", error.Errors[0], StringComparison.Ordinal);
        Assert.Contains("7", error.Errors[0], StringComparison.Ordinal);
    }

    [Fact]
    public void ScenarioFromALaterVersion_AsksToUpdate()
    {
        var json = File.ReadAllText(Format("scenario-v1.json")).Replace("vv.scenario/1", "vv.scenario/2", StringComparison.Ordinal);

        var error = Assert.Throws<DefinitionException>(() => ScenarioDefinition.Parse(json, "future.json"));

        Assert.Contains("업데이트", error.Errors[0], StringComparison.Ordinal);
    }

    [Fact]
    public void ScenarioOpenedAsProject_SaysWhatItIs()
    {
        var error = Assert.Throws<DefinitionException>(() => ProjectStore.Load(Format("scenario-v1.json")));

        Assert.Contains("프로젝트 파일이 아닙니다", error.Errors[0], StringComparison.Ordinal);
    }

    [Fact]
    public void FileWithoutSchema_IsReadAsCurrent()
    {
        Assert.Null(FileFormat.UpgradeIfOlder("""{ "name": "x" }""", "x", "vv.project", 1, NoUpgrades, "프로젝트"));
    }

    [Fact]
    public void CurrentFile_IsNotRewritten_SoErrorsKeepTheirLineNumbers()
    {
        Assert.Null(FileFormat.UpgradeIfOlder("""{ "schema": "vv.project/3" }""", "x", "vv.project", 3, NoUpgrades, "프로젝트"));
    }

    [Fact]
    public void OlderFile_IsUpgradedOneVersionAtATime()
    {
        var steps = new Dictionary<int, Action<JsonObject>>
        {
            [1] = root => root["name"] = root["title"]!.GetValue<string>(),
            [2] = root => root["name"] = root["name"]!.GetValue<string>() + " (v3)",
        };

        var upgraded = FileFormat.UpgradeIfOlder("""{ "schema": "vv.project/1", "title": "Line" }""", "x", "vv.project", 3, steps, "프로젝트");

        var root = JsonNode.Parse(upgraded!)!.AsObject();
        Assert.Equal("vv.project/3", root["schema"]!.GetValue<string>());
        Assert.Equal("Line (v3)", root["name"]!.GetValue<string>());
    }

    [Fact]
    public void OlderFile_WithoutAnUpgradeStep_IsRefusedClearly()
    {
        var error = Assert.Throws<DefinitionException>(() =>
            FileFormat.UpgradeIfOlder("""{ "schema": "vv.project/1" }""", "x", "vv.project", 2, NoUpgrades, "프로젝트"));

        Assert.Contains("형식 1", error.Errors[0], StringComparison.Ordinal);
    }

    [Fact]
    public void SyntaxErrors_StillReportTheirLine()
    {
        var error = Assert.Throws<DefinitionException>(() => ProjectStore.Load(Write("broken.vvproj", "{\n  \"schema\": \"vv.project/1\",\n  \"name\": \n}")));

        Assert.Contains("4행", error.Errors[0], StringComparison.Ordinal);
    }
}
