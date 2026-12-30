using System.Globalization;
using System.Text;

namespace Sovrant.Tools.Processes;

/// <summary>
/// Collects a command's output up to a limit, keeping the start and the end: what went wrong is usually
/// said last. Safe to write from one thread and read from another.
/// </summary>
public sealed class BoundedOutput
{
    /// <summary>The limit for each stream of a command.</summary>
    public const int DefaultCapChars = 256 * 1024;

    private readonly object _gate = new();
    private readonly StringBuilder _head = new();
    private readonly StringBuilder _tail = new();
    private readonly int _half;
    private long _dropped;

    public BoundedOutput(int capChars = DefaultCapChars) => _half = Math.Max(1, capChars / 2);

    public void Append(ReadOnlySpan<char> text)
    {
        lock (_gate)
        {
            var room = Math.Min(_half - _head.Length, text.Length);
            if (room > 0)
            {
                _head.Append(text[..room]);
                text = text[room..];
            }

            if (text.IsEmpty) return;
            _tail.Append(text);

            // Trimmed in blocks, so a long output isn't shifted on every write.
            if (_tail.Length > _half * 2)
            {
                var excess = _tail.Length - _half;
                _tail.Remove(0, excess);
                _dropped += excess;
            }
        }
    }

    public override string ToString()
    {
        lock (_gate)
        {
            var excess = Math.Max(0, _tail.Length - _half);
            var dropped = _dropped + excess;
            var tail = _tail.ToString(excess, _tail.Length - excess);
            return dropped == 0
                ? _head.ToString() + tail
                : string.Create(CultureInfo.InvariantCulture, $"{_head}\n[... {dropped} characters left out ...]\n{tail}");
        }
    }
}
