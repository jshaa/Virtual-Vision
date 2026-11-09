using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using VirtualVision.Abstractions;
using VirtualVision.Application.Cad;
using VirtualVision.Application.Projects;
using VirtualVision.Application.Running;
using VirtualVision.Drivers;
using VirtualVision.Engine;
using VirtualVision.Infrastructure.Plugins;
using VirtualVision.Services;
using VirtualVision.ViewModels;
using Xunit;

namespace VirtualVision.App.Tests;

/// <summary>Screen behavior, tested without a window: the view model holds no UI types and takes its dialogs as a parameter.</summary>
public sealed class ShellViewModelTests
{
    private sealed class FakeDialogs : IUserDialogs
    {
        public string? NextOpen { get; set; }

        public string? NextSave { get; set; }

        public SaveChoice NextChoice { get; set; } = SaveChoice.Discard;

        public int PromptCount { get; private set; }

        public List<string> Errors { get; } = [];

        public Func<CadImportViewModel, bool> OnCadImport { get; set; } = _ => true;

        public bool ConfirmCadImport(CadImportViewModel settings, CadLibrary library) => OnCadImport(settings);

        public string? PickFileToOpen(string title, string filter) => NextOpen;

        public string? PickFileToSave(string title, string filter, string suggestedName) => NextSave;

        public void ShowError(string title, string message) => Errors.Add(title + ": " + message);

        public SaveChoice AskToSave(string projectName)
        {
            PromptCount++;
            return NextChoice;
        }
    }

    private static DriverRegistry Registry() =>
        new([new ModbusPlcDriver(), new VirtualMotionDriver(), new VirtualCameraDriver(), new VirtualIoDriver(), new GenericTcpDriver(), new StaticEquipmentDriver()]);

    private sealed class NoConverter : ICadConverter
    {
        public bool IsAvailable => false;

        public Task ConvertAsync(string source, string output, CancellationToken cancellationToken) => throw new InvalidOperationException();
    }

    private static (ShellViewModel Shell, FakeDialogs Dialogs) Create(IReadOnlyList<PluginLoadFailure>? failures = null)
    {
        var dialogs = new FakeDialogs();
        var registry = Registry();
        var cad = new CadLibrary(Directory.CreateTempSubdirectory("vv-shell-cad").FullName, new NoConverter());
        return (new ShellViewModel(registry, new RunController(registry), dialogs, failures ?? [], cad), dialogs);
    }

    private static string TempFile(string name) => Path.Combine(Directory.CreateTempSubdirectory("vv-shell").FullName, name);

    private static PaletteItem Item(ShellViewModel shell, string typeId) =>
        shell.Palette.SelectMany(g => g.Items).Single(i => i.Type.Id == typeId);

    private static async Task TickUntil(ShellViewModel shell, Func<bool> condition, int timeoutMs = 15000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Condition not reached. Status: " + shell.StatusText + " / " + shell.ScenarioStatus);
            }

            await shell.TickAsync();
            await Task.Delay(5);
        }
    }

    [Fact]
    public async Task EndedTestPeriod_BlocksRuns_ButLeavesEditingAlone()
    {
        var (shell, dialogs) = Create();
        shell.RunBlockedReason = "테스트 버전의 사용 기간이 끝났습니다.";
        shell.AddDeviceCommand.Execute(Item(shell, "camera.virtual"));

        await shell.StartCommand.ExecuteAsync(null);

        Assert.False(shell.IsRunning);
        Assert.Contains(dialogs.Errors, e => e.Contains("사용 기간이 끝났습니다", StringComparison.Ordinal));
        Assert.Single(shell.Devices);
        Assert.True(shell.CanEditLayout);
    }

    // The period is checked when a run starts, not only when the application started: one left open overnight past
    // the last day must stop starting simulations.
    [Fact]
    public async Task RunCheck_IsAskedAtEachStart()
    {
        var (shell, dialogs) = Create();
        string? reason = null;
        var asked = 0;
        shell.RunCheck = () =>
        {
            asked++;
            return reason;
        };
        shell.AddDeviceCommand.Execute(Item(shell, "camera.virtual"));

        await shell.StartCommand.ExecuteAsync(null);
        Assert.True(shell.IsRunning);
        await shell.StopCommand.ExecuteAsync(null);

        reason = "테스트 버전의 사용 기간이 끝났습니다.";
        await shell.StartCommand.ExecuteAsync(null);

        Assert.Equal(2, asked);
        Assert.False(shell.IsRunning);
        Assert.Contains(dialogs.Errors, e => e.Contains("사용 기간이 끝났습니다", StringComparison.Ordinal));
        await shell.DisposeAsync();
    }

    [Fact]
    public void Notice_IsShownOnlyWhenThereIsText()
    {
        var (shell, _) = Create();
        Assert.False(shell.HasNotice);

        shell.NoticeText = "테스트 버전의 사용 기간이 3일 남았습니다.";

        Assert.True(shell.HasNotice);
    }

    [Fact]
    public void Palette_ListsEveryDeviceType_ByCategory()
    {
        var (shell, _) = Create();

        Assert.Equal(6, shell.Palette.Sum(g => g.Items.Count));
        Assert.Contains(shell.Palette, g => g.Title == "카메라");
    }

    [Fact]
    public void AddingDevices_SelectsThem_AndMakesProjectDirty()
    {
        var (shell, _) = Create();

        shell.AddDeviceCommand.Execute(Item(shell, "camera.virtual"));

        var device = Assert.Single(shell.Devices);
        Assert.Same(device, shell.SelectedDevice);
        Assert.Equal(100, device.WidthMm);
        Assert.Contains("*", shell.WindowTitle);
    }

    [Fact]
    public void DropOnCanvas_PlacesDeviceAtThatPosition()
    {
        var (shell, _) = Create();

        shell.AddDeviceAt("plc.modbus", 1500, 250);

        var device = Assert.Single(shell.Devices);
        Assert.Equal(1500, device.X);
        Assert.Equal(250, device.Y);
        Assert.Equal("modbus-tcp", Assert.Single(device.Definition.Faces).Protocol);
    }

    [Fact]
    public void MoveSelected_SnapsToGrid_AndUndoesAsOneStep()
    {
        var (shell, _) = Create();
        shell.AddDeviceAt("camera.virtual", 0, 0);
        shell.AddDeviceAt("camera.virtual", 1000, 0);
        shell.SelectMany(shell.Devices.Select(d => d.Id));

        shell.MoveSelected(123, 77, 50);

        Assert.Equal(100, shell.Devices[0].X);
        Assert.Equal(100, shell.Devices[0].Y);
        Assert.Equal(1100, shell.Devices[1].X);

        shell.UndoCommand.Execute(null);

        Assert.Equal(0, shell.Devices[0].X);
        Assert.Equal(1000, shell.Devices[1].X);
    }

    [Fact]
    public void SelectingSeveral_ShowsNoSingleDevice_InProperties()
    {
        var (shell, _) = Create();
        shell.AddDeviceAt("camera.virtual", 0, 0);
        shell.AddDeviceAt("camera.virtual", 1000, 0);

        shell.SelectMany(shell.Devices.Select(d => d.Id));
        Assert.Null(shell.SelectedDevice);

        shell.SelectOnly(shell.Devices[1].Id);
        Assert.Same(shell.Devices[1], shell.SelectedDevice);
    }

    [Fact]
    public void Rotate_WrapsAroundFullCircle()
    {
        var (shell, _) = Create();
        shell.AddDeviceAt("camera.virtual", 0, 0);

        shell.RotateSelected(-15);

        Assert.Equal(345, shell.Devices[0].YawDeg);
    }

    [Fact]
    public void Properties_EditPoseThroughTheUndoStack()
    {
        var (shell, _) = Create();
        shell.AddDeviceAt("camera.virtual", 0, 0);

        shell.Devices[0].X = 777;
        Assert.Equal(777, shell.Devices[0].Definition.Pose.X);

        shell.UndoCommand.Execute(null);
        Assert.Equal(0, shell.Devices[0].X);
    }

    [Fact]
    public void Overlap_IsWarned_AndClearsWhenFixed()
    {
        var (shell, _) = Create();
        shell.AddDeviceAt("camera.virtual", 0, 0);
        shell.AddDeviceAt("camera.virtual", 50, 0);

        Assert.Single(shell.LayoutIssues);
        Assert.True(shell.Devices[0].HasLayoutIssue);

        shell.Devices[1].X = 500;

        Assert.Empty(shell.LayoutIssues);
        Assert.False(shell.Devices[0].HasLayoutIssue);
    }

    [Fact]
    public void SetSelectedYaw_FromTheRotationHandle_NormalizesAndUndoesAsOneStep()
    {
        var (shell, _) = Create();
        shell.AddDeviceAt("camera.virtual", 0, 0);

        shell.SetSelectedYaw(-90);
        Assert.Equal(270, shell.Devices[0].YawDeg);
        shell.SetSelectedYaw(450);
        Assert.Equal(90, shell.Devices[0].YawDeg);

        shell.UndoCommand.Execute(null);
        Assert.Equal(270, shell.Devices[0].YawDeg);
        shell.UndoCommand.Execute(null);
        Assert.Equal(0, shell.Devices[0].YawDeg);

        shell.SetSelectedYaw(double.NaN);
        Assert.Equal(0, shell.Devices[0].YawDeg);
    }

    [Fact]
    public void StackedDevices_AreNotWarned_ButBelowFloorIs()
    {
        var (shell, _) = Create();
        shell.AddDeviceAt("motion.virtual", 0, 0);
        shell.AddDeviceAt("camera.virtual", 0, 0);
        Assert.Single(shell.LayoutIssues);

        // The camera goes up above the gantry: same footprint, different height.
        shell.Devices[1].Z = 1200;
        Assert.Empty(shell.LayoutIssues);

        shell.Devices[1].Z = -30;
        Assert.Contains(shell.LayoutIssues, i => i.Contains("바닥", StringComparison.Ordinal));
        Assert.True(shell.Devices[1].HasLayoutIssue);
    }

    [Fact]
    public void SelectionSummary_ShowsSizeAndPlacement()
    {
        var (shell, _) = Create();
        shell.AddDeviceAt("motion.virtual", 1200, 300);

        Assert.Contains("800 × 600 × 500 mm", shell.SelectionSummary, StringComparison.Ordinal);
        Assert.Contains("X 1200, Y 300, Z 0 mm", shell.SelectionSummary, StringComparison.Ordinal);

        shell.AddDeviceAt("camera.virtual", 3000, 0);
        shell.SelectMany(shell.Devices.Select(d => d.Id));
        Assert.StartsWith("2개 선택", shell.SelectionSummary, StringComparison.Ordinal);

        shell.SelectOnly(null);
        Assert.StartsWith("선택 없음", shell.SelectionSummary, StringComparison.Ordinal);
    }

    [Fact]
    public void ModelFailure_IsShownOnTheDevice_UntilTheModelLoads()
    {
        var (shell, _) = Create();
        shell.AddDeviceAt("camera.virtual", 0, 0);
        var device = shell.Devices[0];

        shell.ReportModelFailure(device.Id, "파일을 찾을 수 없습니다");
        Assert.True(device.HasModelError);
        Assert.Contains("파일을 찾을 수 없습니다", device.ModelError, StringComparison.Ordinal);
        Assert.Contains(shell.Alarms, a => a.Source == device.Id);

        shell.ReportModelLoaded(device.Id);
        Assert.False(device.HasModelError);
    }

    [Fact]
    public void Settings_RejectBadJson_WithAMessage()
    {
        var (shell, _) = Create();
        shell.AddDeviceAt("camera.virtual", 0, 0);
        var device = shell.Devices[0];

        device.SettingsText = "{ nope";
        device.ApplySettingsCommand.Execute(null);
        Assert.Contains("JSON", device.SettingsError);

        device.SettingsText = """{ "exposureMs": 3 }""";
        device.ApplySettingsCommand.Execute(null);
        Assert.Empty(device.SettingsError);
        Assert.Equal(3, device.Definition.Settings!["exposureMs"]!.GetValue<int>());
    }

    [Fact]
    public void SaveThenOpen_RestoresTheLayout_AndClearsDirty()
    {
        var path = TempFile("line.vvproj");
        var (shell, dialogs) = Create();
        shell.AddDeviceAt("motion.virtual", 1234, 567);
        shell.Devices[0].YawDeg = 90;
        dialogs.NextSave = path;

        shell.SaveProjectCommand.Execute(null);
        Assert.DoesNotContain("*", shell.WindowTitle);

        var (other, otherDialogs) = Create();
        otherDialogs.NextOpen = path;
        other.OpenProjectCommand.Execute(null);

        var device = Assert.Single(other.Devices);
        Assert.Equal(1234, device.X);
        Assert.Equal(90, device.YawDeg);
        Assert.Equal("motion.virtual", device.Definition.Type);
    }

    [Fact]
    public void UnsavedChanges_Prompt_AndCancelKeepsTheProject()
    {
        var (shell, dialogs) = Create();
        shell.AddDeviceAt("camera.virtual", 0, 0);

        dialogs.NextChoice = SaveChoice.Cancel;
        shell.NewProjectCommand.Execute(null);
        Assert.Single(shell.Devices);
        Assert.Equal(1, dialogs.PromptCount);
        Assert.False(shell.ConfirmClose());

        dialogs.NextChoice = SaveChoice.Discard;
        shell.NewProjectCommand.Execute(null);
        Assert.Empty(shell.Devices);
    }

    [Fact]
    public void OpeningBadFile_ShowsError_AndKeepsTheCurrentProject()
    {
        var path = TempFile("bad.vvproj");
        File.WriteAllText(path, "not json");
        var (shell, dialogs) = Create();
        shell.AddDeviceAt("camera.virtual", 0, 0);
        dialogs.NextChoice = SaveChoice.Discard;
        dialogs.NextOpen = path;

        shell.OpenProjectCommand.Execute(null);

        Assert.Single(dialogs.Errors);
        Assert.Single(shell.Devices);
    }

    [Fact]
    public void PluginFailures_AppearAsAlarms()
    {
        var (shell, _) = Create([new PluginLoadFailure(@"C:\plugins\broken", "bad manifest")]);

        var alarm = Assert.Single(shell.Alarms);
        Assert.Contains("bad manifest", alarm.Detail);
    }

    [Fact]
    public void DeviceWithMissingPlugin_CanBeOpened_AndRunIsRefusedWithAReason()
    {
        var path = TempFile("missing.vvproj");
        ProjectStore.Save(path, new ProjectDefinition { Devices = [new DeviceDefinition { Id = "x", Type = "vendor.unknown", DisplayName = "X" }] });
        var (shell, dialogs) = Create();

        Assert.True(shell.OpenProjectFile(path));
        Assert.Contains("플러그인 없음", shell.Devices[0].TypeName);

        shell.StartCommand.Execute(null);
        Assert.False(shell.IsRunning);
        Assert.Contains(dialogs.Errors, e => e.Contains("vendor.unknown", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Start_LocksLayout_AndStop_UnlocksIt()
    {
        var (shell, _) = Create();
        await using (shell)
        {
            shell.AddDeviceAt("camera.virtual", 0, 0);

            await shell.StartCommand.ExecuteAsync(null);

            Assert.True(shell.IsRunning);
            Assert.False(shell.CanEditLayout);
            Assert.False(shell.DeleteSelectedCommand.CanExecute(null));
            Assert.False(shell.AddDeviceCommand.CanExecute(Item(shell, "camera.virtual")));
            shell.AddDeviceAt("camera.virtual", 500, 0);
            Assert.Single(shell.Devices);

            await shell.StopCommand.ExecuteAsync(null);

            Assert.True(shell.CanEditLayout);
            Assert.True(shell.DeleteSelectedCommand.CanExecute(null));
            Assert.Equal(DeviceHealth.Stopped, shell.Devices[0].Health);
        }
    }

    [Fact]
    public async Task ManualMode_OperatesDevices_AndShowsLiveState()
    {
        var (shell, _) = Create();
        await using (shell)
        {
            shell.AddDeviceAt("camera.virtual", 0, 0);
            shell.Devices[0].SettingsText = """{ "exposureMs": 1, "processingMs": 1, "width": 8, "height": 8 }""";
            shell.Devices[0].ApplySettingsCommand.Execute(null);

            await shell.StartCommand.ExecuteAsync(null);
            Assert.Equal(WorkMode.Manual, shell.Mode);

            var trigger = shell.Devices[0].ManualCommands.Single(c => c.Id == "trigger");
            await trigger.ExecuteCommand.ExecuteAsync(null);
            Assert.Equal("트리거됨", trigger.Result);

            await TickUntil(shell, () =>
                shell.Devices[0].Values.Any(v => v.Name == "프레임" && v.Value == "1")
                && shell.Logs.Any(l => l.Kind == "camera.frame"));
            Assert.Equal(DeviceHealth.Running, shell.Devices[0].Health);
        }
    }

    [Fact]
    public async Task ManualCommand_BadInput_ShowsErrorInsteadOfThrowing()
    {
        var (shell, _) = Create();
        await using (shell)
        {
            shell.AddDeviceAt("motion.virtual", 0, 0);
            await shell.StartCommand.ExecuteAsync(null);

            var move = shell.Devices[0].ManualCommands.Single(c => c.Id == "move-abs");
            move.Parameters.Single(p => p.Name == "position").Value = "abc";
            await move.ExecuteCommand.ExecuteAsync(null);

            Assert.StartsWith("오류", move.Result);
        }
    }

    [Fact]
    public async Task FaultInjection_FromProperties_ChangesDeviceBehavior()
    {
        var (shell, _) = Create();
        await using (shell)
        {
            shell.AddDeviceAt("camera.virtual", 0, 0);
            await shell.StartCommand.ExecuteAsync(null);
            var device = shell.Devices[0];
            shell.SelectOnly(device.Id);
            var trigger = device.ManualCommands.Single(c => c.Id == "trigger");

            device.FaultKind = "reject-trigger";
            device.FaultCount = "1";
            await shell.ArmFaultCommand.ExecuteAsync(null);
            await trigger.ExecuteCommand.ExecuteAsync(null);
            Assert.Equal("거부됨", trigger.Result);

            device.FaultProbability = "2";
            await shell.ArmFaultCommand.ExecuteAsync(null);
            Assert.Contains("0에서 1", shell.StatusText);
        }
    }

    [Fact]
    public async Task OperationTest_ShowsWorkingAbnormalAndNotWorking_WithTheReason()
    {
        var (shell, _) = Create();
        await using (shell)
        {
            shell.AddDeviceAt("motion.virtual", 0, 0);
            shell.AddDeviceAt("camera.virtual", 2000, 0);
            var gantry = shell.Devices[0];
            Assert.Equal(DeviceStatusKind.NotWorking, gantry.StatusKind);

            await shell.StartCommand.ExecuteAsync(null);
            await TickUntil(shell, () => shell.WorkingCount == 2);
            Assert.Equal(0, shell.AbnormalCount);
            Assert.Equal("정상적으로 작동", gantry.StatusText);
            Assert.False(gantry.HasStatusReason);

            // A servo alarm strikes halfway through the homing move.
            shell.SelectOnly(gantry.Id);
            gantry.FaultKind = "servo-alarm";
            await shell.ArmFaultCommand.ExecuteAsync(null);
            await gantry.ManualCommands.Single(c => c.Id == "home").ExecuteCommand.ExecuteAsync(null);
            await TickUntil(shell, () => gantry.StatusKind == DeviceStatusKind.Abnormal);
            Assert.Equal(1, shell.AbnormalCount);
            Assert.Equal(1, shell.WorkingCount);
            Assert.Equal("비정상 작동 (알람)", gantry.StatusText);
            Assert.True(gantry.HasStatusReason);

            // The state can reach the screen one tick before the device's alarm event; the reason then follows.
            await TickUntil(shell, () => gantry.StatusReasonText.Contains("Alarm: SERVO", StringComparison.Ordinal));

            await shell.ClearFaultsCommand.ExecuteAsync(null);
            await gantry.ManualCommands.Single(c => c.Id == "reset").ExecuteCommand.ExecuteAsync(null);
            await TickUntil(shell, () => gantry.StatusKind == DeviceStatusKind.Working);
            Assert.Empty(gantry.StatusReason);

            await shell.StopCommand.ExecuteAsync(null);
            Assert.Equal(2, shell.NotWorkingCount);
            Assert.Equal("작동안함", gantry.StatusText);
        }
    }

    [Fact]
    public void Abnormal_WithoutAReason_PointsToTheLog()
    {
        var (shell, _) = Create();
        shell.AddDeviceAt("camera.virtual", 0, 0);
        var device = shell.Devices[0];

        device.Health = DeviceHealth.Faulted;

        Assert.True(device.HasStatusReason);
        Assert.Contains("로그", device.StatusReasonText, StringComparison.Ordinal);

        device.NoteProblem("00:00:00.900", "fault.fired", "drop-frame");
        device.NoteProblem("00:00:01.000", "device.health", "Faulted: boom");
        device.NoteProblem("00:00:01.000", "fault.fired", "drop-frame");
        Assert.Equal("원인: 00:00:01.000 Faulted: boom (device.health)", device.StatusReasonText);

        device.Health = DeviceHealth.Running;
        Assert.False(device.HasStatusReason);
        Assert.Empty(device.StatusReason);
    }

    /// <summary>B1: a port conflict used to end the whole process. It now appears as an alarm, and the run continues.</summary>
    [Fact]
    public async Task B1_PortConflict_BecomesAnAlarm_AndTheRunContinues()
    {
        var blocker = new TcpListener(IPAddress.Loopback, 0);
        blocker.Start();
        var port = ((IPEndPoint)blocker.LocalEndpoint).Port;
        try
        {
            var (shell, _) = Create();
            await using (shell)
            {
                shell.AddDeviceAt("plc.modbus", 0, 0);
                shell.Devices[0].Definition.Faces[0].Settings = new JsonObject { ["port"] = port };

                await shell.StartCommand.ExecuteAsync(null);

                Assert.True(shell.IsRunning);
                Assert.Contains(shell.Alarms, a => a.Kind.Contains("시작 실패", StringComparison.Ordinal));
                Assert.Contains("시작 실패", shell.StatusText);
            }
        }
        finally
        {
            blocker.Stop();
        }
    }

    private const string QuickScenario = """
        {
          "name": "quick",
          "cycle": { "count": 40, "targetMs": 150 },
          "steps": [
            { "type": "trigger", "id": "검사", "device": "camera1", "expect": "ok" },
            { "type": "delay", "id": "이송", "ms": 100 }
          ]
        }
        """;

    [Fact]
    public async Task AutoMode_RunsScenario_AndFillsTactDashboard()
    {
        var (shell, _) = Create();
        await using (shell)
        {
            shell.AddDeviceAt("camera.virtual", 0, 0);
            shell.Devices[0].SettingsText = """{ "exposureMs": 10, "processingMs": 40, "width": 8, "height": 8 }""";
            shell.Devices[0].ApplySettingsCommand.Execute(null);
            shell.SelectedClock = shell.ClockChoices.Single(c => c.Mode == ClockMode.AsFastAsPossible);
            shell.ScenarioText = QuickScenario;

            await shell.RunScenarioCommand.ExecuteAsync(null);
            await TickUntil(shell, () => !shell.IsScenarioRunning);
            for (var i = 0; i < 12; i++)
            {
                await shell.TickAsync();
            }

            Assert.Equal(WorkMode.Auto, shell.Mode);
            Assert.Equal("완료", shell.ScenarioStatus);
            Assert.Equal("40 / 40", shell.Tact.CyclesText);
            Assert.Equal("150.0 ms", shell.Tact.MeanText);
            Assert.Equal("100.0 %", shell.Tact.AchievementText);
            Assert.Equal("이송", shell.Tact.BottleneckText);
            Assert.Equal(2, shell.Tact.Steps.Count);
            Assert.True(shell.SaveReportCommand.CanExecute(null));
        }
    }

    [Fact]
    public async Task Scenario_BadInputs_AreReported_WithoutStarting()
    {
        var (shell, _) = Create();
        await using (shell)
        {
            shell.ScenarioText = "{ broken";
            await shell.RunScenarioCommand.ExecuteAsync(null);
            Assert.StartsWith("오류", shell.ScenarioStatus);
            Assert.False(shell.IsRunning);

            shell.ScenarioText = QuickScenario;
            shell.ScenarioCycles = "abc";
            await shell.RunScenarioCommand.ExecuteAsync(null);
            Assert.Contains("양의 정수", shell.ScenarioStatus);
            Assert.False(shell.IsRunning);

            // The project has no device named camera1: the validator must name it.
            shell.ScenarioCycles = string.Empty;
            await shell.RunScenarioCommand.ExecuteAsync(null);
            Assert.Contains("camera1", shell.ScenarioStatus);
            Assert.False(shell.IsScenarioRunning);
        }
    }

    [Fact]
    public async Task AbortScenario_EndsTheRun_AndReportsIt()
    {
        var (shell, _) = Create();
        await using (shell)
        {
            shell.AddDeviceAt("tcp.text", 0, 0);
            shell.Devices[0].Definition.Faces.Clear();
            shell.ScenarioText = """{ "name": "wait", "steps": [ { "type": "waitMessage", "device": "tcp.1", "equals": "X", "startsCycle": true } ] }""".Replace("tcp.1", shell.Devices[0].Id, StringComparison.Ordinal);

            await shell.RunScenarioCommand.ExecuteAsync(null);
            Assert.True(shell.IsScenarioRunning);

            shell.AbortScenarioCommand.Execute(null);
            await TickUntil(shell, () => !shell.IsScenarioRunning);

            Assert.Contains("사용자 중단", shell.ScenarioStatus);
        }
    }

    [Fact]
    public void LegacyImport_CreatesDevices_AndScenarioText()
    {
        var path = TempFile("config.json");
        File.WriteAllText(path, """{ "Equipment": [ { "Id": "CMD", "DisplayName": "CMD", "Mode": "Server", "Port": 0, "Macros": [] } ] }""");
        var (shell, dialogs) = Create();
        dialogs.NextOpen = path;

        shell.ImportLegacyCommand.Execute(null);

        Assert.Equal("CMD", Assert.Single(shell.Devices).Id);
        Assert.Contains("PICKING_READY", shell.ScenarioText);
    }
}
