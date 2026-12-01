using System.Windows;
using System.Windows.Threading;
using Serilog.Core;
using VirtualVision.Application.Cad;
using VirtualVision.Application.Projects;
using VirtualVision.Application.Running;
using VirtualVision.Bridge.Grpc;
using VirtualVision.Infrastructure.Hosting;
using VirtualVision.Infrastructure.Licensing;
using VirtualVision.Infrastructure.Plugins;
using VirtualVision.Services;
using VirtualVision.ViewModels;
using VirtualVision.Views;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision;

/// <summary>Application entry point: wires the object graph and turns unexpected errors into crash reports and visible messages.</summary>
public partial class App : System.Windows.Application
{
    private AppPaths _paths = null!;
    private Logger _log = null!;
    private string? _sessionMarker;

    /// <inheritdoc />
    protected override void OnStartup(StartupEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnStartup(e);

        _paths = AppPaths.Default();
        _log = AppLogging.Create(_paths.LogDirectory);
        Serilog.Log.Logger = _log;
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnFatalException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        var settings = AppSettings.Load(_paths.SettingsFile, out var settingsProblem);
        if (settingsProblem is not null)
        {
            _log.Warning("Settings file problem, using defaults: {Problem}", settingsProblem);
        }

        // Before any window or view model exists: text is resolved once, when it is created.
        Loc.Use(Loc.Resolve(settings.Language, System.Globalization.CultureInfo.CurrentUICulture));

        if (!AcceptTerms(settings))
        {
            _log.Information("Terms of use declined. Exiting.");
            Shutdown(0);
            return;
        }

        // Checked before this run marks itself, so only earlier runs can count as crashed.
        var endedAbnormally = SessionMarker.CollectAbnormalEnds(_paths.SessionDirectory);
        _sessionMarker = SessionMarker.Begin(_paths.SessionDirectory);
        if (endedAbnormally)
        {
            _log.Warning("The previous run did not end cleanly.");
        }

        var product = ProductInfo.Current;
        var license = SignedLicenseService.ForProduct(_paths, product);
        var edition = ProductEdition.For(product, license);
        _log.Information("Started {Version} ({Channel}). Edition: {Edition}. License: {License}", product.DisplayVersion, product.Channel, edition.Name, license.Current.Message);

        var loaded = ProductPlugins.Load(_paths, SignedLicenseService.PluginPolicy(license));
        var plugins = loaded.Plugins.ToList();
        var failures = loaded.Failures.ToList();
        foreach (var failure in failures)
        {
            _log.Warning("Plugin not loaded: {Directory}: {Reason}", failure.Directory, failure.Reason);
        }

        var registry = new DriverRegistry(plugins.Select(p => p.Driver));
        ShellViewModel? shellForBridge = null;
        var refusedMessage = Loc.F("{0}에서는 외부 프로그램을 동시에 {1}개까지 연결할 수 있어, 추가 연결을 거부했습니다. 라이선스를 구입하세요: {2}", edition.Name, edition.MaxExternalPrograms, edition.WhereToBuy);
        var controller = new RunController(registry, async session =>
        {
            var limits = new BridgeLimits(edition.MaxExternalPrograms, address =>
            {
                _log.Warning("Refused external program {Address}: edition limit {Limit}.", address, edition.MaxExternalPrograms);
                Dispatcher.BeginInvoke(() =>
                {
                    if (shellForBridge is not null)
                    {
                        shellForBridge.StatusText = refusedMessage;
                    }
                });
            });
            var bridge = await GrpcBridgeHost.StartAsync(session, settings.BridgePort, limits);
            return (bridge, bridge.Address);
        }, () => new VirtualVision.Infrastructure.Programs.Win32ProgramHost(), session => ConnectMx(session, edition, text =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (shellForBridge is not null)
                {
                    shellForBridge.StatusText = text;
                }
            });
        }));

        // A connection a crashed run left behind would send MX Component programs to a PLC that is not there.
        if (MxConnection.RecoverLeftover() is { } recovered)
        {
            _log.Information("MX Component: {Message}", recovered);
        }

        var cad = new CadLibrary(Path.Combine(_paths.UserRoot, "cad-cache"), PythonCadConverter.Locate(_paths.UserRoot));
        var shell = new ShellViewModel(registry, controller, new WpfUserDialogs(), failures, cad, $"{edition.Name} · {product.Version}");
        shellForBridge = shell;
        if (edition.LicenseProblem is { } licenseProblem)
        {
            shell.StatusText = licenseProblem;
        }

        var testPeriod = TestBuildPolicy.Evaluate(product, DateTimeOffset.UtcNow);
        var crashNotice = endedAbnormally ? Loc.T("지난번 VirtualVision이 정상적으로 종료되지 않았습니다. 문제가 있었다면 도움말 > 문제 보고로 알려 주세요.") : string.Empty;
        void ShowNotice(TestBuildStatus period) => shell.NoticeText = string.Join("  ", new[] { period.Message, crashNotice }.Where(m => m.Length > 0));
        ShowNotice(testPeriod);
        if (!testPeriod.CanRun)
        {
            _log.Warning("Test period ended on {LastDay}. Simulations are disabled.", testPeriod.LastDay);
        }

        // Checked again whenever a run starts and every half hour, so an application left open across the last day
        // stops starting simulations and its notice counts down.
        shell.RunCheck = () =>
        {
            var period = TestBuildPolicy.Evaluate(product, DateTimeOffset.UtcNow);
            ShowNotice(period);
            return period.CanRun ? edition.CheckRun(shell.Devices.Count) : period.Message;
        };
        if (testPeriod.State != TestBuildState.Unlimited)
        {
            var refresh = new DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
            refresh.Tick += (_, _) => ShowNotice(TestBuildPolicy.Evaluate(product, DateTimeOffset.UtcNow));
            refresh.Start();
        }

        var files = ProductFiles.ForThisApplication();
        var machineId = MachineIdentity.Current();
        var helpActions = new WpfHelpActions();
        shell.BridgePort = () => settings.BridgePort;
        shell.CopyText = helpActions.Copy;
        shell.MxRoutes = ReadMxRoutes;
        shell.Settings = new SettingsViewModel(settings, () => SaveSettings(settings), _paths, helpActions);
        shell.Dvp = new DvpSettingsViewModel(settings, () => SaveSettings(settings), view =>
            new DvpSettingsWindow(view) { Owner = MainWindow }.ShowDialog());
        shell.Help = new HelpViewModel(
            product,
            edition.Summary + Environment.NewLine + license.Current.Message,
            machineId,
            testPeriod.Message,
            _paths,
            files,
            helpActions,
            () => new DiagnosticsContext(
                license.Current.Message,
                machineId,
                plugins.Select(p => $"{p.Manifest.Id} {p.Manifest.Version}").ToList(),
                failures.Select(f => $"{f.Directory}: {f.Reason}").ToList()),
            () => shell.Editor.FilePath,
            language =>
            {
                settings.Language = language;
                SaveSettings(settings);
            },
            file =>
            {
                var result = LicenseInstaller.Install(file, _paths.LicenseFile, ProductLicenseKey.PublicKeyPem, machineId, DateTimeOffset.UtcNow);
                _log.Information("License install from {File}: {Result}", file, result.Message);
                return result;
            },
            async () =>
            {
                using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                var result = await UpdateChecker.CheckAsync(http, product);
                _log.Information("Update check: {State} {Message}", result.State, result.Message);
                return result;
            });
        var samples = files.SampleProjects();
        shell.SetStartItems(settings.RecentProjects, samples);
        shell.ProjectOpened += path =>
        {
            settings.AddRecent(path);
            SaveSettings(settings);
            shell.SetStartItems(settings.RecentProjects, samples);
        };

        // Recovery copies are told apart by the run that owns them, through its session marker. Without a marker this run
        // could not tell another open window's live copy from a crashed one, and might offer or delete it, so recovery
        // stays off for this run instead.
        RecoveryStore? recovery = null;
        if (_sessionMarker is not null)
        {
            recovery = new RecoveryStore(_paths.RecoveryDirectory, Path.GetFileName(_sessionMarker));
            shell.Recovery = recovery;
        }
        else
        {
            _log.Warning("Could not write a session marker in {Directory}; autosave and recovery are off for this run.", _paths.SessionDirectory);
        }

        if (e.Args.Length > 0)
        {
            shell.OpenProjectFile(e.Args[0]);
        }

        if (e.Args.Length > 1)
        {
            shell.LoadScenarioFile(e.Args[1]);
        }

        new MainWindow(shell).Show();
        if (e.Args.Length == 0 && recovery is not null)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => OfferRecovery(shell, recovery));
        }
    }

    /// <summary>
    /// Connects MX Component programs to the run's virtual MELSEC PLC while the run lasts, when the edition includes it.
    /// What happened is shown in the status bar and logged.
    /// </summary>
    private IDisposable? ConnectMx(SimulationSession session, ProductEdition edition, Action<string> show)
    {
        if (MxConnection.Endpoints(session).Count == 0)
        {
            return null;
        }

        if (edition.Check(ProductFeatures.MxComponent) is { } refused)
        {
            var text = Loc.T("MX Component 자동 연결 안 함: ") + refused;
            if (MxConnection.NoteNotRouted(session, text))
            {
                text += " " + MxConnection.NotRoutedWarning;
                _log.Warning("MX Component not routed to the run: {Reason}", refused);
            }

            show(text);
            return null;
        }

        var connection = MxConnection.Begin(session);
        if (connection is { Message.Length: > 0 })
        {
            var text = connection.Message;
            if (!connection.Connected && MxConnection.NoteNotRouted(session, connection.Message))
            {
                text += " " + MxConnection.NotRoutedWarning;
                _log.Warning("MX Component not routed to the run: {Message}", connection.Message);
            }
            else
            {
                _log.Information("MX Component: {Message}", connection.Message);
            }

            show(text);
        }

        return connection;
    }

    /// <summary>
    /// Where MX Component programs go: whether the replacement is registered for this user or for all users, and the
    /// routes in the matching mxshim.ini. Read-only, the same places <c>vv mx status</c> reads.
    /// </summary>
    private static MxRoutes? ReadMxRoutes()
    {
        foreach (var allUsers in new[] { false, true })
        {
            var installer = new VirtualVision.Infrastructure.Mx.MxShimInstaller(new VirtualVision.Infrastructure.Mx.WindowsClassRegistry(allUsers));
            if (installer.Status().Any(s => s.Redirected))
            {
                var folder = allUsers ? Environment.SpecialFolder.CommonApplicationData : Environment.SpecialFolder.LocalApplicationData;
                var ini = Path.Combine(Environment.GetFolderPath(folder), "VirtualVision", "mxshim", "mxshim.ini");
                return VirtualVision.Application.Running.MxRoutes.Parse(true, File.Exists(ini) ? File.ReadAllText(ini) : null);
            }
        }

        return new VirtualVision.Application.Running.MxRoutes(false, []);
    }

    /// <summary>Offers the newest copy of work left unsaved by a run that ended without saving or closing it.</summary>
    private void OfferRecovery(ShellViewModel shell, RecoveryStore recovery)
    {
        // A copy whose run still has its marker belongs to another window that is open right now.
        var lost = recovery.List().Where(entry => !File.Exists(Path.Combine(_paths.SessionDirectory, entry.Owner))).ToList();
        if (lost.Count == 0)
        {
            return;
        }

        var newest = lost[0];
        var message = Loc.F("저장하지 않은 작업이 남아 있습니다.\n\n프로젝트: {0}\n파일: {1}\n자동 저장: {2:yyyy-MM-dd HH:mm}\n\n복구할까요? [아니요]를 누르면 이 복구본을 지웁니다.", newest.ProjectName, newest.OriginalPath ?? Loc.T("(저장한 적 없음)"), newest.SavedAtUtc.ToLocalTime());
        if (MessageBox.Show(MainWindow, message, Loc.T("작업 복구"), MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            _log.Information("Restoring {Project} from {File}.", newest.ProjectName, newest.File);
            shell.RestoreRecovery(newest);
        }
        else
        {
            _log.Information("Recovery of {Project} declined; copy removed.", newest.ProjectName);
            recovery.Discard(newest);
        }
    }

    /// <inheritdoc />
    protected override void OnExit(ExitEventArgs e)
    {
        SessionMarker.End(_sessionMarker);
        _log?.Information("Exited.");
        _log?.Dispose();
        base.OnExit(e);
    }

    /// <summary>Shows the terms of use when this build asks for them and they were not accepted yet.</summary>
    /// <returns>False when the user declined.</returns>
    private bool AcceptTerms(AppSettings settings)
    {
        var product = ProductInfo.Current;
        var path = ProductFiles.ForThisApplication().Terms(product.Channel, Loc.Language);
        string? terms = null;
        try
        {
            terms = path is null ? null : File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warning("Could not read the terms of use: {Problem}", ex.Message);
        }

        if (product.Channel != ProductInfo.DevChannel && terms is null)
        {
            _log.Warning("This {Channel} build ships no terms of use.", product.Channel);
        }

        if (!TermsGate.MustAsk(product, terms, settings.TermsAccepted))
        {
            return true;
        }

        // The terms window is the only window so far; closing it must not end the application by itself.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var accepted = new TermsWindow(terms!).ShowDialog() == true;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        if (accepted)
        {
            settings.TermsAccepted = TermsGate.Fingerprint(terms!);
            SaveSettings(settings);
            _log.Information("Terms of use accepted ({Terms}).", settings.TermsAccepted);
        }

        return accepted;
    }

    private void SaveSettings(AppSettings settings)
    {
        try
        {
            settings.Save(_paths.SettingsFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warning("Could not save settings: {Problem}", ex.Message);
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var report = AppLogging.WriteCrashReport(_paths.CrashDirectory, "UI thread", e.Exception);
        _log.Error(e.Exception, "Unhandled UI exception. Report: {Report}", report);
        MessageBox.Show(Loc.F("예기치 않은 오류가 발생했습니다.\n\n{0}\n\n오류 보고서: {1}", e.Exception.Message, report), "VirtualVision", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        _log.Error(e.Exception, "Unobserved task exception.");
        e.SetObserved();
    }

    private void OnFatalException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception exception)
        {
            var report = AppLogging.WriteCrashReport(_paths.CrashDirectory, "background thread", exception);
            _log.Fatal(exception, "Fatal exception. Report: {Report}", report);
            _log.Dispose();
        }
    }
}
