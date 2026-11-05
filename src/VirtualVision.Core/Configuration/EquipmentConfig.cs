using System.Collections.Generic;

namespace VirtualVision.Core.Configuration
{
    public sealed class EquipmentConfig
    {
        public string Id { get; set; }
        public string DisplayName { get; set; }
        public EquipmentEndpointMode Mode { get; set; }
        public string Host { get; set; }
        public int Port { get; set; }
        public bool AutoAppendCrLf { get; set; }
        public bool IsHeartbeatSource { get; set; }
        public List<MacroConfig> Macros { get; set; }

        public EquipmentConfig()
        {
            Id = string.Empty;
            DisplayName = string.Empty;
            Mode = EquipmentEndpointMode.Server;
            Host = "127.0.0.1";
            AutoAppendCrLf = true;
            Macros = new List<MacroConfig>();
        }
    }
}
