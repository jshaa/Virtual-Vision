using System;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.DependencyInjection;
using VirtualVision.Core.Compatibility;
using VirtualVision.Core.Configuration;
using VirtualVision.Core.Heartbeat;
using VirtualVision.Core.Logging;
using VirtualVision.Core.Networking;
using VirtualVision.Core.Sequence;
using VirtualVision.Core.Sessions;
using VirtualVision.Core.Watchdog;
using VirtualVision.ViewModels;
using VirtualVision.Views;

namespace VirtualVision.Composition
{
    public static class ServiceCollectionExtensions
    {
        public static IServiceCollection AddVisionLineSimulator(this IServiceCollection services, AppConfig config)
        {
            services.AddSingleton(config);
            services.AddSingleton(config.Watchdog);
            services.AddSingleton(config.Heartbeat);
            services.AddSingleton(config.Retry);
            services.AddSingleton(config.Simulation);
            services.AddSingleton(config.Sequence);

            services.AddSingleton<IMessenger>(WeakReferenceMessenger.Default);
            services.AddSingleton(TimeProvider.System);
            services.AddSingleton<SessionManager>();
            services.AddSingleton<EquipmentEndpointFactory>();
            services.AddSingleton<GlobalLogService>();
            services.AddSingleton<WatchdogService>();
            services.AddSingleton<HeartbeatService>();
            services.AddSingleton<SequenceStateMachine>();

            services.AddSingleton<Func<EquipmentConfig, EquipmentTabViewModel>>(sp => equipmentConfig =>
                new EquipmentTabViewModel(equipmentConfig, sp.GetRequiredService<EquipmentEndpointFactory>(), sp.GetRequiredService<IMessenger>()));

            services.AddSingleton<DashboardViewModel>();
            services.AddSingleton<LayoutViewModel>();
            services.AddSingleton<MainViewModel>();
            services.AddSingleton<MainWindow>();

            return services;
        }
    }
}
