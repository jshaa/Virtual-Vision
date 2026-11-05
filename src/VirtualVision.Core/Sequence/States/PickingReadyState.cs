using System;
using System.Threading.Tasks;

namespace VirtualVision.Core.Sequence.States
{
    /// <summary>
    /// Initial / idle state: waiting for the next cycle's PICKING_READY trigger. Deliberately does NOT
    /// reset the step lamps on entry - the previous cycle's final result (all green, or the NG step)
    /// stays visible on the dashboard until a new cycle actually starts.
    /// </summary>
    public sealed class PickingReadyState : ISequenceState
    {
        public Task<ISequenceState> OnEnterAsync(SequenceContext ctx)
        {
            return Task.FromResult<ISequenceState>(null);
        }

        public Task<ISequenceState> HandleAsync(SequenceContext ctx, string rawLine)
        {
            if (rawLine != ctx.Options.PickingReadyTrigger)
            {
                return Task.FromResult<ISequenceState>(null);
            }

            ctx.CycleStartedUtc = ctx.TimeProvider.GetUtcNow();
            foreach (SequenceStepId step in Enum.GetValues(typeof(SequenceStepId)))
            {
                ctx.SetStepStatus(step, StepStatus.Pending);
            }

            ctx.SetStepStatus(SequenceStepId.PickingReady, StepStatus.Complete);
            return Task.FromResult<ISequenceState>(new CalcDataState());
        }
    }
}
