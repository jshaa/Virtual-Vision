using System.Collections.Generic;

namespace VirtualVision.Core.Framing
{
    /// <summary>
    /// Buffers raw bytes across reads and yields complete application-level messages.
    /// One interface so a future binary/length-prefixed framer can be swapped in without touching ClientSession.
    /// </summary>
    public interface IMessageFramer
    {
        IEnumerable<string> Feed(byte[] buffer, int count);
    }
}
