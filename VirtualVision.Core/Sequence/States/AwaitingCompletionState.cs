using System.Threading.Tasks;

namespace VirtualVision.Core.Sequence.States
{
    /// <summary>
    /// Waits for the completion chain: an intermediate TRACKING_DONE followed by the final PLACE_DONE.
    /// If TRACKING_DONE never arrives but PLACE_DONE does (superseding it), TRACKING_DONE is backfilled
    /// to Complete instead of being left stuck on InProgress - the "implicit success" requirement.
    /// </summary>
    public sealed class AwaitingCompletionState : ISequenceState
    {
        public Task<ISequenceState> OnEnterAsync(SequenceContext ctx)
        {
            ctx.SetStepStatus(SequenceStepId.TrackingDone, StepStatus.InProgress);
            ctx.SetStepStatus(SequenceStepId.PlaceDone, StepStatus.InProgress);
            return Task.FromResult<ISequenceState>(null);
        }

        public Task<ISequenceState> HandleAsync(SequenceContext ctx, string rawLine)
        {
            if (rawLine == ctx.Options.TrackingDoneTrigger)
            {
                ctx.SetStepStatus(SequenceStepId.TrackingDone, StepStatus.Complete);
                return Task.FromResult<ISequenceState>(null);
            }

            if (rawLine == ctx.Options.PlaceDoneTrigger)
            {
                ctx.SetStepStatus(SequenceStepId.TrackingDone, StepStatus.Complete); // backfill if it was skipped
                ctx.SetStepStatus(SequenceStepId.PlaceDone, StepStatus.Complete);
                return Task.FromResult<ISequenceState>(new CompleteState());
            }

            return Task.FromResult<ISequenceState>(null);
        }
    }
}
