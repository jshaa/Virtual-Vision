using System.Collections.Generic;
using System.Text;

namespace VirtualVision.Core.Framing
{
    /// <summary>
    /// Splits a byte stream into lines. Accepts CRLF or bare LF on receive (lenient parsing);
    /// CRLF-on-send is a separate, explicit per-equipment setting (the UI's "CR+LF 자동 추가" checkbox).
    /// Retains any trailing partial line across Feed() calls.
    /// </summary>
    public sealed class LineFramer : IMessageFramer
    {
        private readonly List<byte> _buffer = new List<byte>();
        private readonly int _maxLineBytes;

        public LineFramer(int maxLineBytes = 1024 * 1024)
        {
            _maxLineBytes = maxLineBytes;
        }

        public IEnumerable<string> Feed(byte[] buffer, int count)
        {
            for (var i = 0; i < count; i++)
            {
                _buffer.Add(buffer[i]);
            }

            var lines = new List<string>();
            var start = 0;
            for (var i = 0; i < _buffer.Count; i++)
            {
                if (_buffer[i] != (byte)'\n')
                {
                    continue;
                }

                var end = i;
                if (end > start && _buffer[end - 1] == (byte)'\r')
                {
                    end--;
                }

                var lineBytes = _buffer.GetRange(start, end - start).ToArray();
                lines.Add(Encoding.UTF8.GetString(lineBytes));
                start = i + 1;
            }

            if (start > 0)
            {
                _buffer.RemoveRange(0, start);
            }

            if (_buffer.Count > _maxLineBytes)
            {
                _buffer.Clear();
                throw new System.IO.InvalidDataException("Line exceeds the " + _maxLineBytes + " byte limit without a terminator.");
            }

            return lines;
        }
    }
}
