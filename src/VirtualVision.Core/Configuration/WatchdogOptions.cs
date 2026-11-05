namespace VirtualVision.Core.Configuration
{
    public sealed class WatchdogOptions
    {
        public int CumulativeTimeoutMs { get; set; }
        public int StepTimeoutMs { get; set; }
        public int PollIntervalMs { get; set; }

        public WatchdogOptions()
        {
            CumulativeTimeoutMs = 35000;
            StepTimeoutMs = 10000;
            PollIntervalMs = 250;
        }
    }
}
