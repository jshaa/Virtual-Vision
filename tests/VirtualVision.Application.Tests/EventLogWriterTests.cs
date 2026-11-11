using System.Text.Json;
using VirtualVision.Abstractions;
using VirtualVision.Application.Running;
using VirtualVision.Engine;
using Xunit;

namespace VirtualVision.Application.Tests;

/// <summary>The event file a test run keeps as evidence (vv --events).</summary>
public sealed class EventLogWriterTests
{
    private static string TempFile() => Path.Combine(Directory.CreateTempSubdirectory("vv-events").FullName, "sub", "events.jsonl");

    [Fact]
    public void EveryEvent_IsOneJsonLine_WithTimeSourceKindAndDetail()
    {
        var path = TempFile();
        using var engine = new SimulationEngine();
        using (EventLogWriter.Open(engine, path))
        {
            engine.Publish("robot", "tcp.rx", "#1 C_CONNECT");
            engine.Schedule(SimDuration.FromMilliseconds(12.5), () => engine.Publish("robot", "tcp.tx", "#1 \"C_OK\"\t한글", SimEventSeverity.Warning));
            engine.RunUntil();
        }

        engine.Publish("robot", "tcp.tx", "after closing");
        var lines = File.ReadAllLines(path);
        Assert.Equal(2, lines.Length);
        using var second = JsonDocument.Parse(lines[1]);
        Assert.Equal(12.5, second.RootElement.GetProperty("simMs").GetDouble());
        Assert.Equal("robot", second.RootElement.GetProperty("source").GetString());
        Assert.Equal("tcp.tx", second.RootElement.GetProperty("kind").GetString());
        Assert.Equal("#1 \"C_OK\"\t한글", second.RootElement.GetProperty("detail").GetString());
        Assert.Equal("Warning", second.RootElement.GetProperty("severity").GetString());
        Assert.True(DateTimeOffset.TryParse(second.RootElement.GetProperty("wall").GetString(), out _));
        Assert.Contains("한글", lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public void WritingEvents_LeavesTheTraceHashUnchanged()
    {
        static string Run(string? path)
        {
            using var engine = new SimulationEngine();
            using var writer = path is null ? null : EventLogWriter.Open(engine, path);
            engine.Publish("a", "x", "1");
            engine.Schedule(SimDuration.FromMilliseconds(5), () => engine.Publish("a", "y", "2"));
            engine.RunUntil();
            return engine.GetTraceHash();
        }

        Assert.Equal(Run(null), Run(TempFile()));
    }
}
