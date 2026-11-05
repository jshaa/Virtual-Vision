namespace VirtualVision.Core.Configuration
{
    public sealed class HeartbeatOptions
    {
        public int IntervalMs { get; set; }
        public int MissThreshold { get; set; }
        public string PingPayload { get; set; }
        public string PongPayload { get; set; }

        public HeartbeatOptions()
        {
            IntervalMs = 500;
            MissThreshold = 3;
            PingPayload = "PING";
            PongPayload = "PONG";
        }
    }
}
