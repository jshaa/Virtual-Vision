namespace VirtualVision.Core.Configuration
{
    /// <summary>Binds the hardcoded example sequence (State Pattern) to protocol literals and an equipment id.</summary>
    public sealed class SequenceOptions
    {
        public string PrimaryEquipmentId { get; set; }
        public string PickingReadyTrigger { get; set; }
        public string CalcDataMessage { get; set; }
        public string TrackingStartMessage { get; set; }
        public string TrackingDoneTrigger { get; set; }
        public string PlaceDoneTrigger { get; set; }

        public SequenceOptions()
        {
            PrimaryEquipmentId = "CMD";
            PickingReadyTrigger = "PICKING_READY";
            CalcDataMessage = "CALC_DATA";
            TrackingStartMessage = "TRACKING_START";
            TrackingDoneTrigger = "TRACKING_DONE";
            PlaceDoneTrigger = "PLACE_DONE";
        }
    }
}
