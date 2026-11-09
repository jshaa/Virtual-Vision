using System.Text.Json;
using System.Text.Json.Nodes;
using VirtualVision.Application.Scenarios;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.Application.Projects;

/// <summary>Converts the MVP's config.json into a project and a scenario, so existing setups keep working.</summary>
public static class LegacyConfigImporter
{
    private const double LayoutSpacingMm = 800;

    /// <summary>Reads a legacy config.json.</summary>
    /// <param name="path">The file to read.</param>
    /// <returns>The equivalent project, and a scenario reproducing the hardcoded five-step sequence.</returns>
    /// <exception cref="DefinitionException">The file cannot be read as a legacy configuration.</exception>
    public static (ProjectDefinition Project, ScenarioDefinition Scenario) Import(string path)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException ex)
        {
            throw new DefinitionException(path, [Loc.T("JSON 오류: ") + ex.Message]);
        }

        if (root?["Equipment"] is not JsonArray equipment)
        {
            throw new DefinitionException(path, [Loc.T("Equipment 항목이 없어 기존 설정 파일로 볼 수 없습니다.")]);
        }

        var project = new ProjectDefinition { Name = Path.GetFileNameWithoutExtension(path) };
        var heartbeat = root["Heartbeat"];
        var retry = root["Retry"];
        var index = 0;
        foreach (var item in equipment)
        {
            if (item is not null)
            {
                project.Devices.Add(ToDevice(item, heartbeat, retry, index++));
            }
        }

        return (project, ToScenario(root));
    }

    private static string Text(JsonNode? node, string key, string fallback) => node?[key]?.GetValue<string>() ?? fallback;

    private static double Number(JsonNode? node, string key, double fallback) => node?[key]?.GetValue<double>() ?? fallback;

    private static DeviceDefinition ToDevice(JsonNode item, JsonNode? heartbeat, JsonNode? retry, int index)
    {
        var settings = new JsonObject();
        var macros = new JsonArray();
        if (item["Macros"] is JsonArray legacyMacros)
        {
            foreach (var macro in legacyMacros)
            {
                macros.Add(new JsonObject { ["name"] = Text(macro, "Name", string.Empty), ["payload"] = Text(macro, "Payload", string.Empty) });
            }
        }

        settings["macros"] = macros;
        if (item["IsHeartbeatSource"]?.GetValue<bool>() == true)
        {
            settings["heartbeat"] = new JsonObject
            {
                ["intervalMs"] = Number(heartbeat, "IntervalMs", 500),
                ["missThreshold"] = (int)Number(heartbeat, "MissThreshold", 3),
                ["ping"] = Text(heartbeat, "PingPayload", "PING"),
                ["pong"] = Text(heartbeat, "PongPayload", "PONG"),
            };
        }

        var id = Text(item, "Id", "device" + index);
        return new DeviceDefinition
        {
            Id = id,
            Type = "tcp.text",
            DisplayName = Text(item, "DisplayName", id),
            Pose = new Pose { X = index * LayoutSpacingMm },
            Settings = settings,
            Faces =
            [
                new FaceDefinition
                {
                    Protocol = "text-tcp",
                    Settings = new JsonObject
                    {
                        ["mode"] = Text(item, "Mode", "Server").ToLowerInvariant(),
                        ["host"] = Text(item, "Host", "127.0.0.1"),
                        ["port"] = (int)Number(item, "Port", 0),
                        ["appendCrLf"] = item["AutoAppendCrLf"]?.GetValue<bool>() ?? true,
                        ["maxAttempts"] = (int)Number(retry, "MaxAttempts", 3),
                        ["retryDelayMs"] = (int)Number(retry, "DelayBetweenAttemptsMs", 3000),
                    },
                },
            ],
        };
    }

    private static ScenarioDefinition ToScenario(JsonNode root)
    {
        var sequence = root["Sequence"];
        var device = Text(sequence, "PrimaryEquipmentId", "CMD");
        var simulation = root["Simulation"];
        var watchdog = root["Watchdog"];
        var placeDone = Text(sequence, "PlaceDoneTrigger", "PLACE_DONE");
        return new ScenarioDefinition
        {
            Name = "기존 비전-로봇 시퀀스",
            Cycle = new CycleOptions
            {
                Count = 1,
                TimeoutMs = Number(watchdog, "CumulativeTimeoutMs", 35_000),
                StepTimeoutMs = Number(watchdog, "StepTimeoutMs", 10_000),
            },
            AbortOn = new AbortCondition { Device = device, EqualsText = Text(simulation, "AbortSentinel", "ABORT") },
            Steps =
            [
                new WaitMessageStep { Id = "PickingReady", Device = device, EqualsText = Text(sequence, "PickingReadyTrigger", "PICKING_READY"), StartsCycle = true },
                new DelayStep { Id = "CalcDelay", Ms = Number(simulation, "CalcDataDelayMs", 300) },
                new SendStep { Id = "CalcData", Device = device, Payload = Text(sequence, "CalcDataMessage", "CALC_DATA") },
                new SendStep { Id = "TrackingStart", Device = device, Payload = Text(sequence, "TrackingStartMessage", "TRACKING_START") },
                new WaitMessageStep { Id = "TrackingDone", Device = device, EqualsText = Text(sequence, "TrackingDoneTrigger", "TRACKING_DONE"), AlsoCompletedBy = placeDone },
                new WaitMessageStep { Id = "PlaceDone", Device = device, EqualsText = placeDone },
            ],
        };
    }
}
