using System;
using System.Threading.Tasks;
using VirtualVision.Core.Compatibility;

namespace VirtualVision.Core.Sequence.States
{
    /// <summary>Applies the delay-injection knob (simulates vision/GPU compute time) before sending CALC_DATA, then auto-advances.</summary>
    public sealed class CalcDataState : ISequenceState
    {
        public async Task<ISequenceState> OnEnterAsync(SequenceContext ctx)
        {
            ctx.SetStepStatus(SequenceStepId.CalcData, StepStatus.InProgress);

            if (ctx.Simulation.CalcDataDelayMs > 0)
            {
                await ctx.TimeProvider.Delay(TimeSpan.FromMilliseconds(ctx.Simulation.CalcDataDelayMs)).ConfigureAwait(false);
            }

            await ctx.SendToPrimaryAsync(ctx.Options.CalcDataMessage).ConfigureAwait(false);
            ctx.SetStepStatus(SequenceStepId.CalcData, StepStatus.Complete);
            return new TrackingStartState();
        }

        public Task<ISequenceState> HandleAsync(SequenceContext ctx, string rawLine)
        {
            return Task.FromResult<ISequenceState>(null);
        }
    }
}
