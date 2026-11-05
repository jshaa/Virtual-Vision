using System.Collections.Generic;

namespace VirtualVision.Core.Configuration
{
    public sealed class AppConfig
    {
        public List<EquipmentConfig> Equipment { get; set; }
        public WatchdogOptions Watchdog { get; set; }
        public HeartbeatOptions Heartbeat { get; set; }
        public RetryOptions Retry { get; set; }
        public SimulationOptions Simulation { get; set; }
        public SequenceOptions Sequence { get; set; }

        public AppConfig()
        {
            Equipment = new List<EquipmentConfig>();
            Watchdog = new WatchdogOptions();
            Heartbeat = new HeartbeatOptions();
            Retry = new RetryOptions();
            Simulation = new SimulationOptions();
            Sequence = new SequenceOptions();
        }
    }
}
