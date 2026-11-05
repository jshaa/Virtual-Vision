using System;
using System.Threading;
using System.Threading.Tasks;

namespace VirtualVision.Core.Compatibility
{
    /// <summary>
    /// Minimal injectable clock/delay abstraction, hand-rolled instead of taking a dependency on the
    /// Microsoft.Bcl.TimeProvider polyfill (whose net462 build pulls in a Microsoft.Bcl.AsyncInterfaces
    /// version that conflicts with other packages under this project's legacy-csproj restore model).
    /// Real code uses TimeProvider.System; tests can substitute a fake clock by overriding both members.
    /// </summary>
    public abstract class TimeProvider
    {
        public static readonly TimeProvider System = new SystemTimeProvider();

        public abstract DateTimeOffset GetUtcNow();

        public virtual Task Delay(TimeSpan delay, CancellationToken cancellationToken = default(CancellationToken))
        {
            return Task.Delay(delay, cancellationToken);
        }

        private sealed class SystemTimeProvider : TimeProvider
        {
            public override DateTimeOffset GetUtcNow()
            {
                return DateTimeOffset.UtcNow;
            }
        }
    }
}
