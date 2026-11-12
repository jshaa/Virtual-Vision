using VirtualVision.Application.Importing;
using VirtualVision.Application.Projects;
using VirtualVision.Application.Running;
using VirtualVision.Application.Scenarios;
using Xunit;

namespace VirtualVision.Application.Tests;

/// <summary>Reading a program's C# source (Fixtures/source-import/LineApp) into a draft project and scenarios.</summary>
public sealed class SourceImportTests
{
    private static string Source => Path.Combine(AppContext.BaseDirectory, "Fixtures", "source-import", "LineApp");

    private static SourceAnalysis Analysis() => SourceAnalyzer.Analyze(Source);

    [Fact]
    public void Ports_AreFollowedThroughParameters_TextBoxes_AndIniDefaults()
    {
        var peers = Analysis().Peers.ToDictionary(p => p.Name);

        Assert.Equal(["cmd", "hb", "aux"], Analysis().Peers.Select(p => p.Name));
        Assert.Equal("7000", peers["cmd"].Port.Value);
        Assert.Contains(peers["cmd"].Port.Trail, t => t.Contains("txtPort.Text = \"7000\"", StringComparison.Ordinal));
        Assert.Equal("7001", peers["hb"].Port.Value);
        Assert.Equal("7100", peers["aux"].Port.Value);
        Assert.Equal(Certainty.Likely, peers["aux"].Port.Certainty);
        Assert.Contains(peers["cmd"].Host.Trail, t => t.Contains("txtIp.Text = \"192.168.0.5\"", StringComparison.Ordinal));
        Assert.All(peers.Values, p => Assert.True(p.ProgramIsClient));
    }

    [Fact]
    public void Framing_IsLine_WhenTheProgramReadsLines()
    {
        var peer = Analysis().Peers[0];

        Assert.Equal("line", peer.Framing);
        Assert.Equal(Certainty.Certain, peer.FramingCertainty);
        Assert.Equal("utf-8", peer.Encoding);
    }

    [Fact]
    public void Messages_GetTheirDirection_AndCameraWordsAreLeftOut()
    {
        var messages = Analysis().Messages.ToDictionary(m => m.Text);

        Assert.Equal(MessageDirection.ProgramSends, messages["HELLO"].Direction);
        Assert.Equal(MessageDirection.ProgramReceives, messages["HELLO_OK"].Direction);
        Assert.Equal(MessageDirection.ProgramSends, messages["PING"].Direction);
        Assert.Equal(MessageDirection.ProgramReceives, messages["PONG"].Direction);
        Assert.Equal(MessageDirection.ProgramReceives, messages["START"].Direction);
        Assert.Equal(MessageDirection.ProgramSends, messages["DONE"].Direction);
        Assert.DoesNotContain("RGB", messages.Keys);
        Assert.DoesNotContain("COLOR", messages.Keys);
        Assert.Equal([("PING", "PONG")], Analysis().Replies);
    }

    [Fact]
    public void TheConnectButton_IsTheOneWhoseHandlerOpensTheConnection()
    {
        var controls = Analysis().Controls.ToDictionary(c => c.Name);

        Assert.True(controls["btnConnect"].StartsConnection);
        Assert.False(controls["btnCamera"].StartsConnection);
        Assert.Equal("192.168.0.5", controls["txtIp"].Text);
    }

    [Fact]
    public void VendorLibraries_AreNamed_AndSystemLibrariesIgnored()
    {
        var natives = Analysis().Natives;

        var dio = Assert.Single(natives);
        Assert.Equal("cdio.dll", dio.Library);
        Assert.True(dio.Supported);
    }

    [Fact]
    public void TheDraft_LoadsAndPassesValidation_AgainstItsOwnProject()
    {
        var output = Path.Combine(Path.GetTempPath(), $"vv-import-{Environment.ProcessId}-{Environment.TickCount64}");
        try
        {
            var result = SourceImport.Import(Source, output);
            var project = ProjectStore.Load(result.Project);

            Assert.Equal(["cmd", "hb", "aux", "dio"], project.Devices.Select(d => d.Id));
            var hb = project.Devices.Single(d => d.Id == "hb");
            Assert.Equal("PING", hb.Settings!["replies"]![0]!["when"]!.GetValue<string>());
            Assert.Equal(7001, hb.Faces[0].Settings!["port"]!.GetValue<int>());
            Assert.Equal("line", hb.Faces[0].Settings!["framing"]!.GetValue<string>());
            Assert.Contains(result.Scenarios, s => s.EndsWith("fault-hb-no-auto-reply.json", StringComparison.Ordinal));
            Assert.DoesNotContain(result.Scenarios, s => s.EndsWith("fault-cmd-no-auto-reply.json", StringComparison.Ordinal));
            Assert.Contains("txtPort.Text = \"7000\"", File.ReadAllText(result.Report), StringComparison.Ordinal);

            var normal = ScenarioDefinition.Load(result.Scenarios[0]);
            Assert.Contains(normal.Steps, s => s is WaitMessageStep { Device: "cmd", EqualsText: "HELLO" });
            Assert.Contains(normal.Steps, s => s is SendStep { Device: "cmd", Payload: "START" });
            Assert.DoesNotContain(normal.Steps, s => s is WaitMessageStep { EqualsText: "PING" });

            project.Devices.RemoveAll(d => d.Id == "dio");
            var session = SimulationSession.Create(project, ScenarioTests.Registry());
            try
            {
                foreach (var file in result.Scenarios.Where(f => !f.Contains("dio", StringComparison.Ordinal)))
                {
                    Assert.Empty(ScenarioValidator.Validate(ScenarioDefinition.Load(file), session.Host));
                }
            }
            finally
            {
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }
        finally
        {
            Directory.Delete(output, recursive: true);
        }
    }

    [Fact]
    public void TheOutput_MustBeOutsideTheSource()
    {
        Assert.Throws<ArgumentException>(() => SourceImport.Import(Source, Path.Combine(Source, "vv")));
    }
}
