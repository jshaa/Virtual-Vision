namespace VirtualVision.Core.Configuration
{
    public sealed class RetryOptions
    {
        public int MaxAttempts { get; set; }
        public int DelayBetweenAttemptsMs { get; set; }

        public RetryOptions()
        {
            MaxAttempts = 3;
            DelayBetweenAttemptsMs = 3000;
        }
    }
}
