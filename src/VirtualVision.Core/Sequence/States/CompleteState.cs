using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using VirtualVision.Core.Logging;
using VirtualVision.Core.Messaging;

namespace VirtualVision.Core.Sequence.States
{
    /// <summary>Terminal marker for one cycle; immediately hands back to PickingReadyState to await the next one.</summary>
    public sealed class CompleteState : ISequenceState
    {
        public Task<ISequenceState> OnEnterAsync(SequenceContext ctx)
        {
            ctx.Messenger.Send(new CommLogEntryMessage(new LogEntry(ctx.TimeProvider.GetUtcNow(), "SYSTEM", LogDirection.System,
                "사이클 완료")));
            return Task.FromResult<ISequenceState>(new PickingReadyState());
        }

        public Task<ISequenceState> HandleAsync(SequenceContext ctx, string rawLine)
        {
            return Task.FromResult<ISequenceState>(null);
        }
    }
}
