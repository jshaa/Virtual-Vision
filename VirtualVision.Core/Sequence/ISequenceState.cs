using System.Threading.Tasks;

namespace VirtualVision.Core.Sequence
{
    /// <summary>
    /// One state in the hardcoded example sequence (State Pattern, per the MVP spec - a JSON-driven
    /// scenario builder is an explicit later/paid-tier refactor, not built now).
    /// </summary>
    public interface ISequenceState
    {
        /// <summary>
        /// Called on entering this state. Returning a non-null state means "auto-advance immediately"
        /// (e.g. after sending a message with no reply to wait for); returning null means "wait for HandleAsync".
        /// </summary>
        Task<ISequenceState> OnEnterAsync(SequenceContext ctx);

        /// <summary>Called when a line arrives from the primary equipment while this state is current.</summary>
        Task<ISequenceState> HandleAsync(SequenceContext ctx, string rawLine);
    }
}
