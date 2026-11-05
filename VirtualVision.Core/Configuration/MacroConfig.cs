namespace VirtualVision.Core.Configuration
{
    public sealed class MacroConfig
    {
        public string Name { get; set; }
        public string Payload { get; set; }

        public MacroConfig()
        {
            Name = string.Empty;
            Payload = string.Empty;
        }
    }
}
