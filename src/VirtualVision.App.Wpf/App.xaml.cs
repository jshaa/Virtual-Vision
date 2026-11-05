using System.Windows;
using System.Windows.Threading;
using VirtualVision.Application.Running;
using VirtualVision.Bridge.Grpc;
using VirtualVision.Infrastructure.Plugins;
using VirtualVision.Services;
using VirtualVision.ViewModels;

namespace VirtualVision;

/// <summary>Application entry point: wires the object graph and turns unexpected errors into visible messages.</summary>
public partial class App : System.Windows.Application
{
    private const int DefaultBridgePort = 50051;

    /// <inheritdoc />
    protected override void OnStartup(StartupEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += (_, args) => args.SetObserved();

        var plugins = new PluginLoader().LoadAll(System.IO.Path.Combine(AppContext.BaseDirectory, "plugins"));
        var registry = new DriverRegistry(plugins.Plugins.Select(p => p.Driver));
        var controller = new RunController(registry, async session =>
        {
            var bridge = await GrpcBridgeHost.StartAsync(session, DefaultBridgePort);
            return (bridge, bridge.Address);
        });

        var shell = new ShellViewModel(registry, controller, new WpfUserDialogs(), plugins.Failures);
        if (e.Args.Length > 0)
        {
            shell.OpenProjectFile(e.Args[0]);
        }

        if (e.Args.Length > 1)
        {
            shell.LoadScenarioFile(e.Args[1]);
        }

        new MainWindow(shell).Show();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show("예기치 않은 오류가 발생했습니다.\n\n" + e.Exception.Message, "VirtualVision", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
