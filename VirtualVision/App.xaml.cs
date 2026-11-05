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

            // AppDomain.CurrentDomain.BaseDirectory is the .NET Framework equivalent of AppContext.BaseDirectory.
            var configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json");
            var config = ConfigLoader.LoadOrCreateDefault(configPath);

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
