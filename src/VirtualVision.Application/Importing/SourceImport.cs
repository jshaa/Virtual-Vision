using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VirtualVision.Application.Projects;
using VirtualVision.Application.Scenarios;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.Application.Importing;

/// <summary>The files an import wrote.</summary>
/// <param name="Project">The project file.</param>
/// <param name="Scenarios">The scenario drafts, the normal cycle first.</param>
/// <param name="Report">The import report (Markdown).</param>
/// <param name="ToCheck">Number of findings that must be checked by a person.</param>
public sealed record SourceImportResult(string Project, IReadOnlyList<string> Scenarios, string Report, int ToCheck);

/// <summary>
/// Turns the findings of <see cref="SourceAnalyzer"/> into a draft test: a project with a simulated device for each
/// connection (its buttons are the messages the program waits for), a normal-cycle scenario, one scenario per fault for
/// each device, and a report of what was found where and what must be checked. Pass criteria are not guessed: what the
/// program should do under each fault is the tester's decision, so the fault scenarios only provoke it.
/// </summary>
public static class SourceImport
{
    /// <summary>The port given to a connection whose port could not be found, counting up from here.</summary>
    public const int PlaceholderPortBase = 39000;

    /// <summary>The port the cdio.dll stand-in connects to.</summary>
    public const int DioPort = 50300;

    private static readonly (string Kind, double Magnitude, bool NeedsReplies)[] FaultTemplates =
    [
        ("disconnect-after-send", 100, false),
        ("drop-inbound", 0, false),
        ("inbound-delay", 3000, false),
        ("split-outbound", 0, false),
        ("merge-outbound", 0, false),
        ("no-auto-reply", 0, true),
    ];

    /// <summary>Analyzes a source folder and writes the draft into an output folder.</summary>
    /// <param name="sourceFolder">The program's source.</param>
    /// <param name="outputFolder">Where to write; created when missing. Existing files of the same names are replaced.</param>
    /// <returns>What was written.</returns>
    public static SourceImportResult Import(string sourceFolder, string outputFolder)
    {
        var analysis = SourceAnalyzer.Analyze(sourceFolder);
        var fullOutput = Path.GetFullPath(outputFolder);
        if (IsInside(fullOutput, analysis.Root))
        {
            throw new ArgumentException(Loc.T("출력 폴더는 원본 소스 폴더 밖이어야 합니다. 원본은 바꾸지 않습니다."));
        }

        return Write(analysis, fullOutput);
    }

    /// <summary>Writes the draft for an analysis.</summary>
    /// <param name="analysis">The findings.</param>
    /// <param name="outputFolder">Where to write.</param>
    /// <returns>What was written.</returns>
    public static SourceImportResult Write(SourceAnalysis analysis, string outputFolder)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        Directory.CreateDirectory(Path.Combine(outputFolder, "scenarios"));
        var project = BuildProject(analysis, out var ports);
        var projectPath = Path.Combine(outputFolder, Safe(analysis.Name) + ProjectStore.Extension);
        ProjectStore.Save(projectPath, project);

        var normal = BuildNormal(analysis, ports);
        var scenarios = new List<string> { SaveScenario(Path.Combine(outputFolder, "scenarios", "normal.json"), normal) };
        foreach (var device in project.Devices.Where(d => d.Type == "tcp.text"))
        {
            var hasReplies = device.Settings?["replies"] is JsonArray { Count: > 0 };
            foreach (var template in FaultTemplates.Where(t => !t.NeedsReplies || hasReplies))
            {
                scenarios.Add(SaveScenario(Path.Combine(outputFolder, "scenarios", $"fault-{device.Id}-{template.Kind}.json"), BuildFault(normal, device.Id, template.Kind, template.Magnitude)));
            }
        }

        WriteSettingsSuggestion(analysis, outputFolder);
        var report = Path.Combine(outputFolder, "import-report.md");
        var toCheck = WriteReport(report, analysis, ports, projectPath, scenarios);
        return new SourceImportResult(projectPath, scenarios, report, toCheck);
    }

    // Addresses the program reads from its settings file, with the placeholders used in the project: copying these into the
    // settings of a copy of the program makes it talk to the virtual PLC's tags.
    private static void WriteSettingsSuggestion(SourceAnalysis analysis, string outputFolder)
    {
        var lines = analysis.Plcs.SelectMany(PlcTags).Where(t => t.Finding.IniKey is not null)
            .GroupBy(t => t.Finding.IniSection)
            .SelectMany(g => new[] { $"[{g.Key}]" }.Concat(g.Select(t => $"{t.Finding.IniKey}={t.Address}")).Append(string.Empty))
            .ToList();
        var path = Path.Combine(outputFolder, "settings-suggestion.ini");
        if (lines.Count > 0)
        {
            File.WriteAllLines(path, lines);
        }
        else if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private static bool IsInside(string path, string folder)
    {
        var relative = Path.GetRelativePath(folder, path);
        return relative == "." || (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative));
    }

    private static string Safe(string name) => string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    private static string DeviceId(TcpPeerFinding peer, ICollection<string> taken)
    {
        var id = peer.Name;
        for (var n = 2; taken.Contains(id); n++)
        {
            id = $"{peer.Name}{n}";
        }

        taken.Add(id);
        return id;
    }

    // Messages of a heartbeat channel go to the device whose name says so; the rest to the others.
    private static bool IsHeartbeatDevice(string id) => id.Contains("hb", StringComparison.OrdinalIgnoreCase) || id.Contains("heart", StringComparison.OrdinalIgnoreCase);

    private static bool IsHeartbeatMessage(MessageFinding message) =>
        message.Text.StartsWith("H_", StringComparison.Ordinal) || message.Text.StartsWith("HB", StringComparison.Ordinal) ||
        message.Text.Contains("PING", StringComparison.Ordinal) || message.Text.Contains("PONG", StringComparison.Ordinal) ||
        (message.Name?.StartsWith("Hb", StringComparison.OrdinalIgnoreCase) ?? false) || (message.Name?.StartsWith("HB_", StringComparison.Ordinal) ?? false);

    private static List<MessageFinding> MessagesOf(SourceAnalysis analysis, string deviceId, IReadOnlyList<string> deviceIds)
    {
        var hasHeartbeatDevice = deviceIds.Any(IsHeartbeatDevice);
        if (!hasHeartbeatDevice || deviceIds.Count == 1)
        {
            return [.. analysis.Messages];
        }

        return IsHeartbeatDevice(deviceId)
            ? analysis.Messages.Where(IsHeartbeatMessage).ToList()
            : analysis.Messages.Where(m => !IsHeartbeatMessage(m)).ToList();
    }

    private static ProjectDefinition BuildProject(SourceAnalysis analysis, out Dictionary<string, (TcpPeerFinding Peer, int Port, bool Placeholder)> ports)
    {
        var project = new ProjectDefinition { Name = analysis.Name, Seed = 1 };
        ports = [];
        var taken = new List<string>();
        var ids = analysis.Peers.Select(p => DeviceId(p, taken)).ToList();
        var placeholder = PlaceholderPortBase;
        for (var i = 0; i < analysis.Peers.Count; i++)
        {
            var peer = analysis.Peers[i];
            var id = ids[i];
            var known = int.TryParse(peer.Port.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is > 0 and < 65536;
            if (!known)
            {
                port = placeholder++;
            }

            ports[id] = (peer, port, !known);
            var settings = new JsonObject();
            var buttons = MessagesOf(analysis, id, ids).Where(m => m.Direction != MessageDirection.ProgramSends).ToList();
            if (buttons.Count > 0)
            {
                settings["macros"] = new JsonArray(buttons.Select(m => (JsonNode)new JsonObject { ["name"] = m.Text, ["payload"] = m.Text }).ToArray());
            }

            if (IsHeartbeatDevice(id) || ids.Count == 1)
            {
                var replies = analysis.Replies.Select(r => (JsonNode)new JsonObject { ["when"] = r.When, ["send"] = r.Send }).ToArray();
                if (replies.Length > 0)
                {
                    settings["replies"] = new JsonArray(replies);
                }
            }

            project.Devices.Add(new DeviceDefinition
            {
                Id = id,
                Type = "tcp.text",
                DisplayName = $"{peer.Name} ({port})",
                Pose = new Pose { X = 400 + (i * 600), Y = 500 },
                Settings = settings,
                Faces =
                [
                    new FaceDefinition
                    {
                        Protocol = "text-tcp",
                        Settings = FaceSettings(peer, port),
                    },
                ],
            });
        }

        if (analysis.Natives.Any(n => n.Family.StartsWith("Contec DIO", StringComparison.Ordinal)))
        {
            project.Devices.Add(new DeviceDefinition
            {
                Id = "dio",
                Type = "io.virtual",
                DisplayName = "Contec DIO",
                Pose = new Pose { X = 400, Y = 1300 },
                Settings = new JsonObject { ["inputs"] = 16, ["outputs"] = 16 },
                Faces = [new FaceDefinition { Protocol = "cdio", Settings = new JsonObject { ["port"] = DioPort, ["deviceName"] = "DIO000" } }],
            });
        }

        foreach (var plc in analysis.Plcs)
        {
            project.Devices.Add(new DeviceDefinition
            {
                Id = analysis.Plcs.Count == 1 ? "plc" : $"plc{analysis.Plcs.ToList().IndexOf(plc) + 1}",
                Type = "plc.melsec",
                DisplayName = "MELSEC PLC (MX Component)",
                Pose = new Pose { X = 1000, Y = 1300 },
                Settings = new JsonObject
                {
                    ["tags"] = new JsonArray(PlcTags(plc).Select(t => (JsonNode)new JsonObject
                    {
                        ["name"] = t.Name,
                        ["address"] = t.Address,
                        ["type"] = SourceAnalyzer.IsBitDevice(t.Address) ? "bool" : "int16",
                    }).ToArray()),
                },
                Faces = [new FaceDefinition { Protocol = "mc-protocol", Settings = new JsonObject { ["host"] = "127.0.0.1", ["port"] = 5000 } }],
            });
        }

        return project;
    }

    private static JsonObject FaceSettings(TcpPeerFinding peer, int port)
    {
        var settings = new JsonObject
        {
            ["mode"] = peer.ProgramIsClient ? "server" : "client",
            ["host"] = "127.0.0.1",
            ["port"] = port,
            ["framing"] = peer.Framing,
            ["textEncoding"] = peer.Encoding,
        };
        if (!peer.ProgramIsClient)
        {
            // The program may still be starting when the run begins: keep trying for a while.
            settings["maxAttempts"] = 60;
            settings["retryDelayMs"] = 1000;
        }

        if (peer.Fields is { Count: > 0 } fields)
        {
            settings["fields"] = new JsonArray(fields.Select(f =>
            {
                var field = new JsonObject { ["name"] = f.Name, ["type"] = f.Type };
                if (f.Length > 0)
                {
                    field["length"] = f.Length;
                }

                if (f.Default is { } initial)
                {
                    field["default"] = initial;
                }

                return (JsonNode)field;
            }).ToArray());
        }

        return settings;
    }

    /// <summary>A PLC tag with the address to use: the one in the code, or a placeholder in a free range.</summary>
    private sealed record PlcTag(string Name, string Address, bool Placeholder, PlcTagFinding Finding);

    // Placeholders: bits from M1000, words from D1000. Names that say DATA, COUNT, NO, NUM, VALUE or MODEL are words.
    private static List<PlcTag> PlcTags(PlcFinding plc)
    {
        var bit = 1000;
        var word = 1000;
        var tags = new List<PlcTag>();
        foreach (var tag in plc.Tags)
        {
            if (tag.Address.Value is { } address)
            {
                tags.Add(new PlcTag(Safe(tag.Name), address, false, tag));
                continue;
            }

            var isWord = System.Text.RegularExpressions.Regex.IsMatch(tag.Name, "(DATA|INFO|COUNT|_NO|NUM|VALUE|CODE|RESULT)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            tags.Add(new PlcTag(Safe(tag.Name), isWord ? $"D{word++}" : $"M{bit++}", true, tag));
        }

        return tags;
    }

    private static ScenarioDefinition BuildNormal(SourceAnalysis analysis, Dictionary<string, (TcpPeerFinding Peer, int Port, bool Placeholder)> ports)
    {
        var scenario = new ScenarioDefinition
        {
            Name = analysis.Name + " - normal (draft)",
            Cycle = new CycleOptions { Count = 1, StepTimeoutMs = 10000, TimeoutMs = 60000, OnFailure = "stop" },
        };

        if (analysis.Executable is { } exe)
        {
            scenario.Setup.Add(new LaunchStep { Id = "launch", Program = "app", Path = exe, TimeoutMs = 60000 });
            foreach (var box in analysis.Controls.Where(c => c.Kind == "TextBox" && c.Name.Contains("ip", StringComparison.OrdinalIgnoreCase) && System.Net.IPAddress.TryParse(c.Text ?? string.Empty, out _)))
            {
                scenario.Setup.Add(new UiStep { Id = $"ip {box.Name}", Program = "app", Action = "setText", Control = "name:" + box.Name, Text = "127.0.0.1" });
            }

            var connect = ConnectButtons(analysis);
            if (connect.Count == 1)
            {
                scenario.Setup.Add(new UiStep { Id = "connect (check)", Program = "app", Control = "name:" + connect[0].Name });
            }
        }

        var ids = ports.Keys.ToList();
        foreach (var id in ids.OrderBy(IsHeartbeatDevice))
        {
            foreach (var message in MessagesOf(analysis, id, ids))
            {
                if (analysis.Replies.Any(r => r.When == message.Text || r.Send == message.Text))
                {
                    continue; // Answered by the device itself.
                }

                scenario.Steps.Add(message.Direction switch
                {
                    MessageDirection.ProgramSends => new WaitMessageStep { Id = $"{id}: wait {message.Text} (draft)", Device = id, EqualsText = message.Text },
                    _ => new SendStep { Id = $"{id}: send {message.Text} (draft)", Device = id, Payload = message.Text },
                });
            }
        }

        foreach (var plc in analysis.Plcs)
        {
            var id = analysis.Plcs.Count == 1 ? "plc" : $"plc{analysis.Plcs.ToList().IndexOf(plc) + 1}";
            foreach (var tag in PlcTags(plc))
            {
                // What the program writes is its output, even if it also reads it back for display.
                if (!SourceAnalyzer.IsBitDevice(tag.Address))
                {
                    continue;
                }

                if (tag.Finding.ProgramWrites)
                {
                    scenario.Steps.Add(new WaitTagStep { Id = $"{id}: wait {tag.Name} ON (draft)", Device = id, Tag = tag.Name, EqualsValue = 1 });
                }
                else if (tag.Finding.ProgramReads)
                {
                    scenario.Steps.Add(new SetTagStep { Id = $"{id}: {tag.Name} ON (draft)", Device = id, Tag = tag.Name, Value = 1 });
                }
            }
        }

        if (scenario.Steps.Count == 0)
        {
            scenario.Steps.Add(new DelayStep { Id = "fill in the cycle", Ms = 1000 });
        }

        return scenario;
    }

    // Buttons whose click handler opens the connection; failing that, buttons labeled as connecting.
    private static List<ControlFinding> ConnectButtons(SourceAnalysis analysis)
    {
        var traced = analysis.Controls.Where(c => c.StartsConnection).ToList();
        return traced.Count > 0
            ? traced
            : analysis.Controls.Where(c => c.Kind == "Button" && c.Text is { } text &&
                (text.Contains("연결", StringComparison.Ordinal) || text.Contains("Connect", StringComparison.OrdinalIgnoreCase)) &&
                !text.Contains("해제", StringComparison.Ordinal) && !text.Contains("Disconnect", StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private static ScenarioDefinition BuildFault(ScenarioDefinition normal, string device, string kind, double magnitude)
    {
        var copy = ScenarioDefinition.Parse(JsonSerializer.Serialize(normal, DefinitionJson.Options), "normal.json");
        copy.Name = $"{normal.Name.Replace(" - normal (draft)", string.Empty, StringComparison.Ordinal)} - {device} {kind} (draft)";
        copy.Cycle.OnFailure = "continue";
        copy.Steps.Insert(0, new FaultStep { Id = $"fault {kind}", Device = device, Kind = kind, Count = 1, Magnitude = magnitude });
        return copy;
    }

    private static string SaveScenario(string path, ScenarioDefinition scenario)
    {
        File.WriteAllText(path, JsonSerializer.Serialize(scenario, DefinitionJson.Options));
        return path;
    }

    private static string Mark(Certainty certainty) => certainty switch
    {
        Certainty.Certain => Loc.T("확실"),
        Certainty.Likely => Loc.T("추정"),
        _ => Loc.T("확인 필요"),
    };

    private static string Cell(string? text) => (text ?? "-").Replace("|", "\\|", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);

    private static int WriteReport(string path, SourceAnalysis analysis, Dictionary<string, (TcpPeerFinding Peer, int Port, bool Placeholder)> ports, string projectPath, IReadOnlyList<string> scenarios)
    {
        var toCheck = 0;
        var text = new StringBuilder();
        text.AppendLine(Loc.F("# 소스 가져오기 보고서: {0}", analysis.Name));
        text.AppendLine();
        text.AppendLine(Loc.F("원본: `{0}` (C# 파일 {1}개, 원본은 읽기만 했습니다)", analysis.Root, analysis.FileCount));
        text.AppendLine(Loc.F("프로젝트: `{0}`", projectPath));
        text.AppendLine(Loc.F("실행 파일: `{0}`", analysis.Executable ?? Loc.T("찾지 못함")));
        text.AppendLine();
        text.AppendLine(Loc.T("이 결과는 초안입니다. 판정 기준(장애 때 프로그램이 해야 할 일)은 만들지 않았습니다. '확인 필요'와 '추정' 항목을 보고 고친 뒤 실행하세요."));
        text.AppendLine();

        text.AppendLine(Loc.T("## 통신 연결"));
        text.AppendLine();
        text.AppendLine(Loc.T("| 장치 | 프로그램 역할 | 포트 | 포트 근거 | 프레이밍 | 프레이밍 근거 | 주소 설정 위치 | 생성 위치 |"));
        text.AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var (id, (peer, port, placeholder)) in ports)
        {
            var portCertainty = placeholder ? Certainty.Unverified : peer.Port.Certainty;
            toCheck += portCertainty == Certainty.Certain ? 0 : 1;
            toCheck += peer.FramingCertainty == Certainty.Certain ? 0 : 1;
            text.AppendLine($"| {id} | {(peer.ProgramIsClient ? Loc.T("클라이언트") : Loc.T("서버"))} | {port} ({Mark(portCertainty)}) | {Cell(string.Join(" → ", peer.Port.Trail))} | {peer.Framing} ({Mark(peer.FramingCertainty)}) | {Cell(peer.FramingReason)} | {Cell(peer.Host.Trail.Count > 0 ? string.Join(" → ", peer.Host.Trail) : null)} | {peer.Where} |");
        }

        if (ports.Count == 0)
        {
            text.AppendLine(Loc.T("| - | TCP 연결을 찾지 못했습니다 | | | | | | |"));
        }

        text.AppendLine();
        foreach (var (id, (peer, _, _)) in ports.Where(p => p.Value.Peer.Fields is { Count: > 0 }))
        {
            text.AppendLine();
            text.AppendLine(Loc.F("{0}의 레코드 필드: {1}", id, string.Join(", ", peer.Fields!.Select(f => f.Length > 0 ? $"{f.Name}:{f.Type}[{f.Length}]" : $"{f.Name}:{f.Type}"))));
        }

        text.AppendLine();
        text.AppendLine(Loc.T("프로그램의 장비 주소를 127.0.0.1로 바꿔야 가상 장치에 연결됩니다. '주소 설정 위치'를 보세요."));
        text.AppendLine();

        text.AppendLine(Loc.T("## 메시지"));
        text.AppendLine();
        text.AppendLine(Loc.T("| 메시지 | 상수 | 방향 | 위치 |"));
        text.AppendLine("|---|---|---|---|");
        foreach (var message in analysis.Messages)
        {
            var direction = message.Direction switch
            {
                MessageDirection.ProgramSends => Loc.T("프로그램 → 장치"),
                MessageDirection.ProgramReceives => Loc.T("장치 → 프로그램"),
                _ => Loc.T("확인 필요"),
            };
            toCheck += message.Direction == MessageDirection.Unknown ? 1 : 0;
            text.AppendLine($"| `{message.Text}` | {Cell(message.Name)} | {direction} | {message.Where} |");
        }

        text.AppendLine();
        foreach (var (when, send) in analysis.Replies)
        {
            text.AppendLine(Loc.F("자동 응답: `{0}`를 받으면 `{1}`로 답합니다 (하트비트로 추정).", when, send));
        }

        text.AppendLine();
        text.AppendLine(Loc.T("정상 시나리오의 단계 순서는 소스에 나온 순서로 만든 초안입니다. 실제 시퀀스 순서로 고치세요."));
        text.AppendLine();

        foreach (var plc in analysis.Plcs)
        {
            text.AppendLine(Loc.T("## PLC (MX Component)"));
            text.AppendLine();
            text.AppendLine(Loc.F("프로그램이 MX Component({0})로 PLC에 접속합니다. `vv mx install`로 가상 PLC에 연결하세요. 논리 국번: {1}", plc.Library, plc.Station.Value is { Length: > 0 } station ? station : Loc.T("설정 파일에서 읽음 (확인 필요)")));
            text.AppendLine();
            text.AppendLine(Loc.T("| 태그 | 주소 | 프로그램 동작 | 주소 근거 | 위치 |"));
            text.AppendLine("|---|---|---|---|---|");
            foreach (var tag in PlcTags(plc))
            {
                toCheck += tag.Placeholder ? 1 : 0;
                var use = tag.Finding.ProgramWrites ? Loc.T("씀 (PLC가 기다림)") : Loc.T("읽음 (PLC가 씀)");
                var source = tag.Finding.IniKey is { } key ? $"INI [{tag.Finding.IniSection}] {key}" : Cell(string.Join(" → ", tag.Finding.Address.Trail));
                text.AppendLine($"| {tag.Name} | {tag.Address} {(tag.Placeholder ? "(" + Loc.T("임시") + ")" : string.Empty)} | {use} | {source} | {tag.Finding.Where} |");
            }

            text.AppendLine();
            if (PlcTags(plc).Any(t => t.Placeholder))
            {
                text.AppendLine(Loc.T("주소를 코드에서 찾지 못한 태그에는 임시 주소를 넣었습니다. 현장 주소로 바꾸거나, 프로그램 설정 파일을 settings-suggestion.ini처럼 맞추세요(프로그램 사본에서)."));
                text.AppendLine();
            }
        }

        text.AppendLine(Loc.T("## 화면 컨트롤"));
        text.AppendLine();
        text.AppendLine(Loc.T("| 이름 | 종류 | 글자 | 위치 |"));
        text.AppendLine("|---|---|---|---|");
        foreach (var control in analysis.Controls.Where(c => c.Kind != "Label"))
        {
            text.AppendLine($"| `name:{control.Name}` | {control.Kind} | {Cell(control.Text)} | {control.Where} |");
        }

        var connect = ConnectButtons(analysis);
        text.AppendLine();
        text.AppendLine(connect.Count == 1
            ? Loc.F("연결 버튼으로 `{0}`를 시나리오 준비 단계에 넣었습니다(확인 필요).", connect[0].Name)
            : Loc.F("연결 버튼 후보 {0}개: 맞는 것을 ui 단계로 넣으세요.", connect.Count));
        toCheck += connect.Count == 0 ? 0 : 1;
        text.AppendLine();

        text.AppendLine(Loc.T("## 장비 라이브러리"));
        text.AppendLine();
        text.AppendLine(Loc.T("| 라이브러리 | 종류 | VirtualVision 지원 | 위치 |"));
        text.AppendLine("|---|---|---|---|");
        // One row per product family: an SDK is often a dozen assemblies.
        foreach (var family in analysis.Natives.GroupBy(n => n.Family == "?" ? n.Library : n.Family))
        {
            var first = family.First();
            var library = family.Count() == 1 ? first.Library : Loc.F("{0} 외 {1}개", first.Library, family.Count() - 1);
            text.AppendLine($"| {Cell(library)} | {Cell(first.Family)} | {(first.Supported ? first.Support : Loc.T("미지원 (이 구간은 시험할 수 없음)"))} | {first.Where} |");
        }

        text.AppendLine();
        text.AppendLine(Loc.T("## 만든 시나리오"));
        text.AppendLine();
        foreach (var scenario in scenarios)
        {
            text.AppendLine($"- `{Path.GetFileName(scenario)}`");
        }

        text.AppendLine();
        text.AppendLine(Loc.T("장애 시나리오는 장애를 일으키기만 합니다. 각 장애에서 프로그램이 해야 할 일(재접속, 오류 표시, 작업 중단 등)을 정해 waitLog나 waitMessage 단계로 판정을 넣으세요."));
        text.AppendLine();
        text.AppendLine(Loc.F("확인할 항목: {0}개", toCheck));
        File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));
        return toCheck;
    }
}
