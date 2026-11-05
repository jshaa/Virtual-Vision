namespace VirtualVision.Core.Configuration
{
    /// <summary>Simulator-only test knobs (delay/fault injection) - not part of the real protocol.</summary>
    public sealed class SimulationOptions
    {
        public int CalcDataDelayMs { get; set; }
        public string NgPayload { get; set; }
        public string AbortSentinel { get; set; }

        public SimulationOptions()
        {
            CalcDataDelayMs = 300;
            NgPayload = "NG";
            AbortSentinel = "ABORT";
        }
    }
}
