using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using VirtualVision.Composition;
using VirtualVision.Core.Configuration;
using VirtualVision.Core.Heartbeat;
using VirtualVision.Core.Sequence;
using VirtualVision.Core.Watchdog;

namespace VirtualVision
{
    public partial class App : Application
    {
        private ServiceProvider _serviceProvider;
        private CancellationTokenSource _backgroundCts;

        protected override async void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            DispatcherUnhandledException += (s, args) =>
            {
                ShowFatal("처리되지 않은 오류", args.Exception);
                args.Handled = true;
            };
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (s, args) =>
            {
                System.Diagnostics.Trace.TraceError("Unobserved task exception: " + args.Exception);
                args.SetObserved();
            };

            // AppDomain.CurrentDomain.BaseDirectory is the .NET Framework equivalent of AppContext.BaseDirectory.
            var configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json");
            AppConfig config;
            try
            {
                config = ConfigLoader.LoadOrCreateDefault(configPath);
            }
            catch (Exception ex)
            {
                ShowFatal("설정 파일을 읽을 수 없습니다: " + configPath, ex);
                Shutdown(1);
                return;
            }

            var services = new ServiceCollection().AddVisionLineSimulator(config);
            _serviceProvider = services.BuildServiceProvider();

            var watchdog = _serviceProvider.GetRequiredService<WatchdogService>();
            var sequence = _serviceProvider.GetRequiredService<SequenceStateMachine>();
            watchdog.Register(sequence);
            await sequence.StartAsync();

            _backgroundCts = new CancellationTokenSource();
#pragma warning disable 4014
            watchdog.RunAsync(_backgroundCts.Token);
#pragma warning restore 4014

            var heartbeat = _serviceProvider.GetRequiredService<HeartbeatService>();
            var heartbeatEquipmentIds = config.Equipment.Where(eq => eq.IsHeartbeatSource).Select(eq => eq.Id).ToList();
            heartbeat.Start(heartbeatEquipmentIds, _backgroundCts.Token);

            var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
            mainWindow.Show();
        }

        private static void ShowFatal(string title, Exception ex)
        {
            MessageBox.Show(title + "\n\n" + ex.Message, "VirtualVision", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (_backgroundCts != null)
            {
                _backgroundCts.Cancel();
            }

            if (_serviceProvider != null)
            {
                _serviceProvider.Dispose();
            }

            base.OnExit(e);
        }
    }
}
