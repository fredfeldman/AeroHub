using System.Text;

namespace AeroHub.Infrastructure.ExternalDecoders;

/// <summary>
/// Reads lines like <see cref="TextReader.ReadLineAsync()"/>, but never holds more than
/// <c>maximumLength + 1</c> characters of one line: the rest of an over-long line is skipped
/// as it arrives. A caller sees an over-long line as one longer than <c>maximumLength</c>.
/// </summary>
public sealed class BoundedLineReader(TextReader reader, int maximumLength)
{
    private readonly char[] _buffer = new char[8192];
    private readonly StringBuilder _line = new();
    private int _position;
    private int _length;
    private bool _skipLineFeed;

    /// <summary>The next line without its terminator, or null at the end of the stream.</summary>
    public async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken = default)
    {
        _line.Clear();
        var readAnything = false;

        while (true)
        {
            if (_position == _length)
            {
                _length = await reader.ReadAsync(_buffer.AsMemory(), cancellationToken);
                _position = 0;

                if (_length == 0)
                {
                    return readAnything ? _line.ToString() : null;
                }
            }

            // The "\n" of a "\r\n" that was split across two reads.
            if (_skipLineFeed)
            {
                _skipLineFeed = false;

                if (_buffer[_position] == '\n')
                {
                    _position++;
                    continue;
                }
            }

            readAnything = true;

            if (ConsumeBuffered())
            {
                return _line.ToString();
            }
        }
    }

    /// <summary>
    /// Moves buffered text into the line, keeping at most <c>maximumLength + 1</c> characters;
    /// true once the line's terminator was reached.
    /// </summary>
    private bool ConsumeBuffered()
    {
        var available = _buffer.AsSpan(_position, _length - _position);
        var end = available.IndexOfAny('\r', '\n');
        var text = end < 0 ? available : available[..end];
        var room = maximumLength + 1 - _line.Length;

        if (room > 0)
        {
            _line.Append(text[..Math.Min(text.Length, room)]);
        }

        if (end < 0)
        {
            _position = _length;
            return false;
        }

        _skipLineFeed = available[end] == '\r';
        _position += end + 1;
        return true;
    }
}
