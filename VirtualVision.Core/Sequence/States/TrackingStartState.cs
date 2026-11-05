using System.Threading.Tasks;

namespace VirtualVision.Core.Sequence.States
{
    /// <summary>Sends TRACKING_START immediately (no delay), then auto-advances to wait for the completion chain.</summary>
    public sealed class TrackingStartState : ISequenceState
    {
        public async Task<ISequenceState> OnEnterAsync(SequenceContext ctx)
        {
            ctx.SetStepStatus(SequenceStepId.TrackingStart, StepStatus.InProgress);
            await ctx.SendToPrimaryAsync(ctx.Options.TrackingStartMessage).ConfigureAwait(false);
            ctx.SetStepStatus(SequenceStepId.TrackingStart, StepStatus.Complete);
            return new AwaitingCompletionState();
        }

        public Task<ISequenceState> HandleAsync(SequenceContext ctx, string rawLine)
        {
            return Task.FromResult<ISequenceState>(null);
        }
    }
}
