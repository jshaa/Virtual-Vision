namespace VirtualVision.Core.Sequence
{
    /// <summary>The 5 lamps on the dashboard, in order. Hardcoded for the MVP's one example sequence.</summary>
    public enum SequenceStepId
    {
        PickingReady,
        CalcData,
        TrackingStart,
        TrackingDone,
        PlaceDone
    }

    public enum StepStatus
    {
        Pending,
        InProgress,
        Complete,
        NG
    }
}
