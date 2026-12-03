namespace Seiton.Core.Parsing;

/// <summary>
/// Finds the line and the column of byte offsets. The count continues from the offset before, because the parser asks for
/// a position of every scalar, mostly in document order. A count from the start of the document for each of them makes the
/// parse time grow with the number of scalars times the size of the document.
/// </summary>
internal struct TextPositionCursor
{
    private int _offset;
    private int _line; // 0-based, so that a default cursor is at the start of the document
    private int _lineStart;

    /// <summary>Starts at a position that <see cref="Locate"/> returned for the same source.</summary>
    public TextPositionCursor(ReadOnlySpan<byte> source, TextPosition known)
    {
        _offset = Math.Min(known.Offset, source.Length);
        _line = known.Line - 1;
        _lineStart = _offset - (known.Column - 1);
    }

    public TextPosition Locate(ReadOnlySpan<byte> source, int offset)
    {
        var end = Math.Min(offset, source.Length);
        if (end < _lineStart)
        {
            // An alias replays its anchor, so the reader goes back and then forward again. An anchor near the start of a
            // long document is reached from the start, because the way back to it is longer.
            if (end < _lineStart - end)
            {
                this = default;
            }
            else
            {
                _line -= source[end.._lineStart].Count((byte)'\n');
                _lineStart = source[..end].LastIndexOf((byte)'\n') + 1;
            }
        }

        if (end > _offset)
        {
            var passed = source[_offset..end];
            var lastBreak = passed.LastIndexOf((byte)'\n');
            if (lastBreak >= 0)
            {
                _line += passed.Count((byte)'\n');
                _lineStart = _offset + lastBreak + 1;
            }
        }

        _offset = end;
        return new TextPosition(offset, _line + 1, end - _lineStart + 1);
    }
}
