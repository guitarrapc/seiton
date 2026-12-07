using System.Buffers;
using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using VYaml.Parser;

namespace Seiton.Core.Parsing;

internal ref struct VYamlStreamAdapter : IYamlStreamReader
{
    private YamlParser _parser;
    private readonly Memory<byte> _source;
    private readonly bool _keysOnly;
    private int _scalarSliceCursor;
    private int _unquotedScalarEnd; // the end of the scalar TryFindNext found last, or -1 when it is quoted or there is none
    private int _propertyCursor; // the end of the last anchor or alias that was found in the source
    private int _aliasOffset; // the alias of the current event, or -1
    private TextPositionCursor _positionCursor;
    private TextPositionCursor _replayPositionCursor; // a replayed scalar is at its anchor, which can be far before the alias

    // What was found for the scalar of the current event. The parser may ask for its slice, quoting
    // and start in any order and more than once, and a second search would start behind the scalar.
    // Cleared when the reader moves to another event.
    private bool _sliceResolved;
    private Utf8Slice _resolvedSlice;
    private int _resolvedCursorAfter;
    private bool _resolvedQuoted;
    private int _resolvedStart; // the opening quote of a quoted scalar
    private bool _valueRestored; // the value is in _restoredValue

    // The value of the current scalar with the blanks of its text in place of the NUL bytes that the YAML parser can write
    // for the first blanks of a long run. Rented on the first scalar whose value has a NUL byte.
    private byte[]? _restoredValue;
    private int _restoredLength;

    // Anchor/alias resolution state (all null/false until first anchor is encountered)
    private List<AnchorEvent>? _recordedEvents;                          // the events of all anchored nodes, each one once
    private Dictionary<int, int>? _anchorStarts;                         // id of a complete anchor, index of its first event
    private List<(int Id, int Start, int Depth)>? _openAnchors;          // anchored collections that are being read, outermost first
    private int _recordingDepth;                                         // collections that are open in the outermost anchor
    private List<(int Index, int Depth)>? _replays;                      // aliases that are being replayed, outermost first
    private bool _isReplaying;                                           // true when serving a virtual event
    private AnchorEvent _virtualCurrent;                                 // current event when _isReplaying

    // Limits for aliases. Each event counts as a node, as for GitHub, but only an event of an alias can be over a limit.
    private const int MaxNodes = 50_000;
    private const int MaxReplayedTextBytes = 15 * 1024 * 1024;
    private int _nodeCount;
    private int _depth;
    private int _replayedTextBytes;

    // Anchor usage tracking for unused-anchor detection
    private Dictionary<int, (string Name, TextPosition Position)>? _definedAnchors;  // anchor id �� (name, position)
    private HashSet<int>? _referencedAnchorIds;                                       // anchor ids used by aliases
    private List<(string Name, TextPosition Position, TextPosition AnchorPosition)>? _recursiveAliases;            // recursive alias occurrences

    private bool _poolReturned;

    /// <summary>Creates a new adapter wrapping the given UTF-8 YAML bytes for pull-based parsing.</summary>
    /// <param name="bytes">The document.</param>
    /// <param name="keysOnly">
    /// <c>true</c> to read nothing but the text of keys. Anchors and aliases are not resolved and scalars are not located,
    /// because both cost time and memory for each node that is skipped. Without its location, a value keeps the NUL bytes
    /// that the YAML parser can write for the blanks of a long run.
    /// </param>
    public VYamlStreamAdapter(Memory<byte> bytes, bool keysOnly = false)
    {
        _source = bytes;
        _keysOnly = keysOnly;
        _scalarSliceCursor = 0;
        _unquotedScalarEnd = -1;
        _aliasOffset = -1;
        _parser = YamlParser.FromBytes(bytes);
    }

    // Set when the UnsafeAccessor target cannot be resolved at runtime (e.g. a future
    // VYaml version renames ReturnPool, or an aggressive trimmer strips it despite the
    // DynamicDependency root). Pooling then degrades to a no-op instead of failing every
    // parse from inside a finally block.
    private static bool s_returnPoolUnavailable;

    /// <summary>
    /// Returns VYaml's internal parser/tokenizer buffers to their thread-local pool.
    /// VYaml only exposes this as the internal <c>YamlParser.ReturnPool</c> (its own
    /// <c>YamlSerializer</c> calls it after every deserialize); without this call the pool
    /// stays empty and every parse allocates fresh tokenizer buffers. Idempotent — the pool
    /// has no double-return guard, so returning twice would hand the same buffers to two
    /// renters. The adapter must not be read after disposal.
    /// </summary>
    public void Dispose()
    {
        if (_restoredValue is { } restored)
        {
            _restoredValue = null;
            _valueRestored = false;
            ArrayPool<byte>.Shared.Return(restored);
        }

        if (_poolReturned || s_returnPoolUnavailable)
        {
            return;
        }

        _poolReturned = true;
        try
        {
            ReturnParserPool(ref _parser);
        }
        catch (MissingMethodException)
        {
            s_returnPoolUnavailable = true;
        }
    }

    [DynamicDependency("ReturnPool", typeof(YamlParser))]
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ReturnPool")]
    private static extern void ReturnParserPool(ref YamlParser parser);

    public YamlEventKind CurrentKind =>
        _isReplaying ? _virtualCurrent.Kind : MapEventKind(_parser.CurrentEventType);

    public bool End =>
        !_isReplaying && _parser.End;

    public TextPosition CurrentStart
    {
        get
        {
            if (_isReplaying)
                return _virtualCurrent.Start;

            var mark = _parser.CurrentMark;
            // VYaml's CurrentMark for scalars advances past the token to the next token's
            // position rather than staying at the scalar itself. For empty/null scalars, use
            // the backward-scan helper. A non-empty scalar is found in the source, and starts at
            // its opening quote when it has one.
            if (_parser.CurrentEventType == ParseEventType.Scalar)
            {
                if (_parser.IsNullScalar())
                {
                    // Implicit null ? backward-scan from next token.
                    var correctedOffset = ResolveEmptyScalarStart(mark.Position);
                    return ComputePositionFromOffset(correctedOffset);
                }

                if (_parser.GetScalarAsUtf8().Length == 0)
                {
                    var correctedOffset = ResolveEmptyScalarStart(mark.Position);
                    return ComputePositionFromOffset(correctedOffset);
                }

                ResolveCurrentScalar();
                return ComputePositionFromOffset(_resolvedStart);
            }

            if (_parser.CurrentEventType == ParseEventType.Alias)
            {
                return AliasStart();
            }

            return new TextPosition(mark.Position, mark.Line, mark.Col);
        }
    }

    public TextPosition CurrentEnd => CurrentStart;

    /// <summary>
    /// Moves the search position behind the scalar of the current event before the reader leaves
    /// it. The parser matches a known key by its value and does not read its slice. Without this
    /// step, the scalar after the key is looked for at the key.
    /// </summary>
    private void LeaveCurrentScalar()
    {
        if (_sliceResolved)
        {
            _scalarSliceCursor = _resolvedCursorAfter;
            _sliceResolved = false;
            return;
        }

        if (_isReplaying || _parser.CurrentEventType != ParseEventType.Scalar)
        {
            return;
        }

        // A null word and the header of a block scalar without lines are text of the source too. Otherwise
        // the next scalar is first tried at that text, and that text with the text after it can spell its
        // value. An implicit null has no text.
        if (!_parser.TryGetScalarAsSpan(out var value))
        {
            return;
        }

        // A block scalar without lines has an empty value, and so has a plain scalar that the YAML parser starts at a tab
        // and ends before any text. An empty value cannot be searched, so the search position moves by the mark of the
        // tokenizer, which is behind the next token. The mark can be behind the text of a key, so the position moves to the
        // start of the mark's line. For an empty key at a tab, the mark is behind its colon on the line of the tab, and a
        // search from the start of that line would try the tab again. So when the colon in front of the mark has white space
        // behind it and only blanks and indicators in front of it on its line, the position moves to the mark. A colon
        // without white space behind it is text, such as a key ':' that the mark is behind. For an empty quoted scalar, the
        // search position does not move this way, because many of them can be on one long line and each move would read
        // that line back to the search position. The search skips their text instead.
        if (value.IsEmpty && _parser.IsNullScalar())
        {
            var source = _source.Span;
            var mark = Math.Clamp(_parser.CurrentMark.Position, _scalarSliceCursor, source.Length);
            var keyStart = mark > 0 && source[mark - 1] == (byte)':' && ScalarSourceText.IsWhiteSpaceOrEnd(source, mark)
                ? source[..(mark - 1)].LastIndexOfAnyExcept(" \t"u8) + 1
                : -1;
            _scalarSliceCursor = keyStart >= 0 && ScalarSourceText.FollowsIndicatorsOnly(source, keyStart)
                ? mark
                : _scalarSliceCursor + source[_scalarSliceCursor..mark].LastIndexOfAny((byte)'\r', (byte)'\n') + 1;
            return;
        }

        // The word of a null is found like any other scalar. When it is not the next token, its bytes are searched, so a
        // later null word does not read the same text again.
        ResolveCurrentScalar();
        _scalarSliceCursor = _resolvedCursorAfter;
        _sliceResolved = false;
    }

    public bool Read()
    {
        if (_keysOnly)
        {
            return _parser.Read();
        }

        LeaveCurrentScalar();

        if (_replays is { Count: > 0 })
        {
            ReplayNext();
            return true;
        }
        _isReplaying = false;

        if (!_parser.Read())
            return false;

        var eventType = _parser.CurrentEventType;
        if (eventType == ParseEventType.Alias)
        {
            ReadAlias();
            return true;
        }

        _nodeCount++;
        var kind = MapEventKind(eventType);
        var isCollectionStart = kind is YamlEventKind.MappingStart or YamlEventKind.SequenceStart;
        if (isCollectionStart)
        {
            _depth++;
        }
        else if (kind is YamlEventKind.MappingEnd or YamlEventKind.SequenceEnd)
        {
            _depth--;
        }

        var isRecorded = _openAnchors is { Count: > 0 };

        // VYaml keeps the last anchor for events that are not a node in the source, which are the end of a collection and the
        // null of an item without a value. Each anchor has an id of its own, also when its name is used again.
        if ((isCollectionStart || kind == YamlEventKind.Scalar)
            && _parser.TryGetCurrentAnchor(out var anchor)
            && (_definedAnchors is null || !_definedAnchors.ContainsKey(anchor.Id)))
        {
            // Track anchor definition for unused-anchor detection
            _definedAnchors ??= new Dictionary<int, (string Name, TextPosition Position)>();
            _definedAnchors[anchor.Id] = (anchor.Name, ResolveAnchorPosition(anchor.Name));

            _recordedEvents ??= new List<AnchorEvent>(16);
            if (isCollectionStart)
            {
                _openAnchors ??= [];
                _openAnchors.Add((anchor.Id, _recordedEvents.Count, _recordingDepth));
            }
            else
            {
                _anchorStarts ??= [];
                _anchorStarts[anchor.Id] = _recordedEvents.Count;
            }

            isRecorded = true;
        }

        if (isRecorded)
        {
            _recordedEvents!.Add(SnapshotCurrentEvent());
            if (isCollectionStart)
            {
                _recordingDepth++;
            }
            else if (kind is YamlEventKind.MappingEnd or YamlEventKind.SequenceEnd)
            {
                _recordingDepth--;
                var innermost = _openAnchors![^1];
                if (innermost.Depth == _recordingDepth)
                {
                    _openAnchors.RemoveAt(_openAnchors.Count - 1);
                    _anchorStarts ??= [];
                    _anchorStarts[innermost.Id] = innermost.Start;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Moves to the first event of the node that the alias stands for. An alias of an anchor that is not complete is
    /// recursive, and stays an alias.
    /// </summary>
    private void ReadAlias()
    {
        // VYaml throws for an alias without an anchor.
        _parser.TryGetCurrentAnchor(out var anchor);

        // The mark can be behind the alias, so it is found from the cursor. The alias starts at the mark at the latest.
        _aliasOffset = FindNodeProperty((byte)'*', anchor.Name, _parser.CurrentMark.Position + 1 + anchor.Name.Length);
        var isInAnchor = _openAnchors is { Count: > 0 };
        if (_anchorStarts is not null && _anchorStarts.TryGetValue(anchor.Id, out var start))
        {
            // Track alias reference for unused-anchor detection
            _referencedAnchorIds ??= [];
            _referencedAnchorIds.Add(anchor.Id);

            if (isInAnchor)
            {
                // Not the events of its node, because aliases of aliases would grow exponentially.
                _recordedEvents!.Add(new AnchorEvent { Kind = YamlEventKind.Alias, AliasedIndex = start });
            }

            _replays ??= [];
            _replays.Add((start, 0));
            ReplayNext();
            return;
        }

        _nodeCount++;
        if (isInAnchor)
        {
            _recursiveAliases ??= [];
            var anchorPos = _definedAnchors != null && _definedAnchors.TryGetValue(anchor.Id, out var anchorEntry)
                ? anchorEntry.Position
                : default;
            var aliasPos = AliasStart();
            _recursiveAliases.Add((anchor.Name, aliasPos, anchorPos));

            // Mark the anchor as referenced so it's not reported as unused
            _referencedAnchorIds ??= [];
            _referencedAnchorIds.Add(anchor.Id);

            // The alias stays an alias in each copy.
            _recordedEvents!.Add(new AnchorEvent { Kind = YamlEventKind.Alias, AliasedIndex = -1, Start = aliasPos });
        }
    }

    /// <summary>Moves to the next event of the innermost alias that is being replayed. There is one.</summary>
    private void ReplayNext()
    {
        while (true)
        {
            var (index, depth) = _replays![^1];
            var replayed = _recordedEvents![index];
            if (replayed.Kind is YamlEventKind.MappingStart or YamlEventKind.SequenceStart)
            {
                depth++;
                _depth++;
            }
            else if (replayed.Kind is YamlEventKind.MappingEnd or YamlEventKind.SequenceEnd)
            {
                depth--;
                _depth--;
            }

            if (depth == 0)
            {
                _replays.RemoveAt(_replays.Count - 1);
            }
            else
            {
                _replays[^1] = (index + 1, depth);
            }

            if (replayed is { Kind: YamlEventKind.Alias, AliasedIndex: >= 0 })
            {
                _replays.Add((replayed.AliasedIndex, 0));
                continue;
            }

            _nodeCount++;
            _replayedTextBytes += replayed.ScalarBytes?.Length ?? 0;
            ThrowIfOverLimit();

            _virtualCurrent = replayed;
            _isReplaying = true;
            return;
        }
    }

    private void ThrowIfOverLimit()
    {
        string message;
        if (_nodeCount > MaxNodes)
        {
            message = $"The alias expansion exceeds the maximum allowed {MaxNodes} YAML nodes";
        }
        else if (_replayedTextBytes > MaxReplayedTextBytes)
        {
            message = "The alias expansion exceeds the maximum allowed 15 MB of text";
        }
        else if (_depth > _parser.MaxDepth)
        {
            // The message of VYaml for the document with a copy for each alias. The parser is recursive, so its stack needs this limit.
            message = $"The nesting depth exceeds the maximum allowed depth of {_parser.MaxDepth}";
        }
        else
        {
            return;
        }

        // The parser is at the outermost alias. VYaml counts columns from 0.
        var alias = AliasStart();
        throw new YamlParserException(new Marker(alias.Position, alias.Line, alias.Col - 1), message);
    }

    public void SkipHeader()
    {
        _sliceResolved = false;
        _parser.SkipAfter(ParseEventType.DocumentStart);
        _nodeCount = 3; // the starts of the stream and of the document, and the root
        _depth = 1;

        // The root is not read with Read(), so its anchor is not seen there. It counts as used, because an alias of the root
        // is in the root and is not resolved.
        if (!_keysOnly && _parser.TryGetCurrentAnchor(out var anchor))
        {
            _definedAnchors = new Dictionary<int, (string Name, TextPosition Position)> { [anchor.Id] = (anchor.Name, ResolveAnchorPosition(anchor.Name)) };
            _referencedAnchorIds = new HashSet<int> { anchor.Id };
        }
    }

    /// <summary>
    /// Skips the current node. Its events are read like all others, because they can be part of an anchored node, and
    /// an anchor or alias in a skipped node has the same effect on the rest of the document as one in a used node.
    /// </summary>
    public void SkipCurrentNode()
    {
        if (_keysOnly
            || (!_isReplaying && CurrentKind is not (YamlEventKind.Scalar or YamlEventKind.Alias or YamlEventKind.SequenceStart or YamlEventKind.MappingStart)))
        {
            // VYaml throws when it is not at a node, and the parse ends with a fatal error.
            _parser.SkipCurrentNode();
            return;
        }

        var depth = 0;
        do
        {
            if (CurrentKind is YamlEventKind.SequenceStart or YamlEventKind.MappingStart)
            {
                depth++;
            }
            else if (CurrentKind is YamlEventKind.SequenceEnd or YamlEventKind.MappingEnd)
            {
                depth--;
            }

            if (!Read())
            {
                return;
            }
        }
        while (depth > 0);
    }

    public ReadOnlySpan<byte> GetScalarUtf8()
    {
        if (_isReplaying)
        {
            return _virtualCurrent.ScalarBytes is { } b ? b.AsSpan() : ReadOnlySpan<byte>.Empty;
        }

        if (_parser.IsNullScalar())
        {
            return ReadOnlySpan<byte>.Empty;
        }

        if (!_keysOnly && _parser.CurrentEventType == ParseEventType.Scalar)
        {
            // The value can have blanks that only the text of the scalar has, so the scalar is found first.
            ResolveCurrentScalar();
            if (_valueRestored)
            {
                return _restoredValue.AsSpan(0, _restoredLength);
            }
        }

        return _parser.GetScalarAsUtf8();
    }

    public Utf8Slice GetScalarSlice()
    {
        if (_isReplaying)
            return _virtualCurrent.Slice;

        if (_parser.IsNullScalar())
        {
            var emptyStart = _scalarSliceCursor <= _source.Length ? _scalarSliceCursor : _source.Length;
            return new Utf8Slice(emptyStart, 0);
        }

        ResolveCurrentScalar();
        _scalarSliceCursor = _resolvedCursorAfter;
        return _resolvedSlice;
    }

    /// <summary>Finds the scalar of the current event. The search position does not move.</summary>
    private void ResolveCurrentScalar()
    {
        if (_sliceResolved)
        {
            return;
        }

        _sliceResolved = true;
        _valueRestored = false;
        var utf8 = _parser.GetScalarAsUtf8();
        var cursor = _scalarSliceCursor;
        if (cursor == _unquotedScalarEnd)
        {
            // The YAML parser reads the blanks and line breaks behind a plain or block scalar as a part of it, or fails on a
            // tab in them, so no plain scalar starts at such a tab. The search would try some of these tabs as the start of a
            // plain scalar.
            var next = _source.Span[cursor..].IndexOfAnyExcept(" \t\r\n"u8);
            cursor = next < 0 ? _source.Length : cursor + next;
        }

        var blanks = utf8.Contains((byte)0) ? CopyToRestoredValue(utf8) : default;
        if (ScalarSourceText.TryFindNext(_source.Span, cursor, utf8, blanks, out var textStart, out var textLength, out _resolvedQuoted))
        {
            if (!blanks.IsEmpty)
            {
                utf8 = blanks;
                _valueRestored = true;
            }

            _resolvedStart = _resolvedQuoted ? textStart - 1 : textStart;
            _resolvedSlice = _resolvedQuoted ? SliceQuotedText(textStart, textLength, utf8) : new Utf8Slice(textStart, textLength);
            _resolvedCursorAfter = _resolvedQuoted ? textStart + textLength + 1 : textStart + textLength;
            _unquotedScalarEnd = _resolvedQuoted ? -1 : _resolvedCursorAfter;
            return;
        }

        // The bytes of the value are searched when its spelling is not understood. The mark of the tokenizer is never
        // before the end of the scalar.
        var source = _source.Span;
        var mark = Math.Clamp(_parser.CurrentMark.Position, cursor, source.Length);
        var index = source[cursor..mark].IndexOf(utf8);
        if (index >= 0)
        {
            _resolvedStart = cursor + index;
            _resolvedSlice = new Utf8Slice(_resolvedStart, utf8.Length);
            _resolvedCursorAfter = _resolvedStart + utf8.Length;
            return;
        }

        // This is a guess. The next scalar is not before the line of the mark in most documents.
        _resolvedStart = Math.Min(mark, Math.Max(0, source.Length - utf8.Length));
        _resolvedSlice = new Utf8Slice(_resolvedStart, Math.Min(utf8.Length, source.Length));
        _resolvedCursorAfter = Math.Max(cursor, source[..mark].LastIndexOfAny((byte)'\r', (byte)'\n') + 1);
    }

    private Span<byte> CopyToRestoredValue(ReadOnlySpan<byte> utf8)
    {
        if (_restoredValue is null || _restoredValue.Length < utf8.Length)
        {
            if (_restoredValue is { } previous)
            {
                _restoredValue = null;
                ArrayPool<byte>.Shared.Return(previous);
            }

            _restoredValue = ArrayPool<byte>.Shared.Rent(utf8.Length);
        }

        var value = _restoredValue.AsSpan(0, utf8.Length);
        utf8.CopyTo(value);
        _restoredLength = utf8.Length;
        return value;
    }

    private Utf8Slice SliceQuotedText(int start, int length, ReadOnlySpan<byte> utf8)
    {
        // A slice can only show bytes that are in the source. When the scalar's own text
        // holds the decoded value ("feature\\" holds `feature\`), that part is the slice.
        // Otherwise the slice is the source text, escapes included.
        var valueInText = length == utf8.Length ? -1 : _source.Span.Slice(start, length).IndexOf(utf8);
        return valueInText >= 0 ? new Utf8Slice(start + valueInText, utf8.Length) : new Utf8Slice(start, length);
    }

    public string? GetScalarString()
    {
        if (_isReplaying)
        {
            if (_virtualCurrent.ScalarBytes == null) return null;
            return System.Text.Encoding.UTF8.GetString(_virtualCurrent.ScalarBytes);
        }
        return _parser.CurrentEventType != ParseEventType.Scalar || _parser.IsNullScalar() ? null : System.Text.Encoding.UTF8.GetString(GetScalarUtf8());
    }

    public ScalarTag GetScalarTag()
    {
        if (_isReplaying)
            return _virtualCurrent.Tag;

        // Check VYaml's internal null-scalar flag before GetScalarUtf8() ? null scalars
        // return an empty span but should be tagged as Null, not Str.
        if (_parser.IsNullScalar())
            return ScalarTag.Null;

        var value = GetScalarUtf8();
        if (value.Length == 0)
        {
            return ScalarTag.Str;
        }

        if (value.SequenceEqual("null"u8) || value.SequenceEqual("~"u8))
        {
            return ScalarTag.Null;
        }

        if (value.SequenceEqual("true"u8) || value.SequenceEqual("false"u8))
        {
            return ScalarTag.Bool;
        }

        if (Utf8Parser.TryParse(value, out long _, out var consumedInt) && consumedInt == value.Length)
        {
            return ScalarTag.Int;
        }

        if (Utf8Parser.TryParse(value, out double _, out var consumedFloat) && consumedFloat == value.Length)
        {
            return ScalarTag.Float;
        }

        return ScalarTag.Str;
    }

    public bool IsExplicitNull()
    {
        if (_isReplaying)
            return _virtualCurrent.ExplicitNull;

        // Explicit null: IsNullScalar() is true AND TryGetScalarAsSpan succeeds
        // (meaning "null" or "~" is present in the source bytes).
        // Implicit empty (e.g. `key:`): IsNullScalar() is true but TryGetScalarAsSpan fails.
        return _parser.IsNullScalar() && _parser.TryGetScalarAsSpan(out _);
    }

    public bool IsScalarQuoted()
    {
        if (_isReplaying)
            return _virtualCurrent.IsQuoted;

        if (_parser.CurrentEventType != ParseEventType.Scalar || _parser.IsNullScalar())
            return false;

        ResolveCurrentScalar();
        return _resolvedQuoted;
    }

    // Anchor / alias resolution helpers

    internal void RegisterAnchoredScalars(AstArena arena)
    {
        if (_recordedEvents is null)
        {
            return;
        }

        foreach (var item in _recordedEvents)
        {
            if (item.Kind == YamlEventKind.Scalar && item.Slice.Length > 0)
            {
                arena.RegisterAnchoredScalar(item.Slice.Offset);
            }
        }
    }

    /// <summary>
    /// Snapshots the current VYaml parser event for anchor recording.
    /// Captures the <see cref="Utf8Slice"/> by peeking (save/restore cursor) so that
    /// replayed scalars carry a valid offset+length into the source buffer, and the
    /// <see cref="WorkflowParser"/> can still call <see cref="GetScalarSlice"/> normally
    /// afterwards.  When replayed, positions point to the anchor definition site, which is
    /// acceptable for our diagnostic ranges.
    /// </summary>
    private AnchorEvent SnapshotCurrentEvent()
    {
        var kind = CurrentKind;
        if (kind == YamlEventKind.Scalar)
        {
            // Peek the slice (save/restore cursor) so the subsequent GetScalarSlice() call
            // from WorkflowParser operates from the same cursor position as if we hadn't
            // looked at the slice here.
            var savedCursor = _scalarSliceCursor;
            var slice = GetScalarSlice();
            _scalarSliceCursor = savedCursor;

            var isNull = _parser.IsNullScalar();
            return new AnchorEvent
            {
                Kind = kind,
                ScalarBytes = isNull ? [] : GetScalarUtf8().ToArray(),
                Slice = slice,
                Tag = GetScalarTag(),
                IsQuoted = IsScalarQuoted(),
                ExplicitNull = isNull && _parser.TryGetScalarAsSpan(out _),
                Start = CurrentStart,
            };
        }
        return new AnchorEvent { Kind = kind, Start = CurrentStart };
    }

    /// <summary>The name and position of each anchor that was read, in document order. <c>null</c> when there is none.</summary>
    public Dictionary<int, (string Name, TextPosition Position)>.ValueCollection? DefinedAnchors => _definedAnchors?.Values;

    /// <summary>
    /// Writes the anchors that were defined but never referenced by an alias, with the position where each was defined,
    /// into <paramref name="buffer"/>. Returns their number, which can be larger than the buffer.
    /// </summary>
    public int GetUnusedAnchors(Span<(string Name, TextPosition Position)> buffer)
    {
        if (_definedAnchors == null || _definedAnchors.Count == 0)
            return 0;

        int count = 0;
        foreach (var (id, info) in _definedAnchors)
        {
            if (_referencedAnchorIds == null || !_referencedAnchorIds.Contains(id))
            {
                if (count < buffer.Length)
                    buffer[count] = info;
                count++;
            }
        }
        return count;
    }

    /// <summary>
    /// Writes the recursive aliases, with the anchor name, the position of the alias and the position of the anchor, into
    /// <paramref name="buffer"/>. Returns their number, which can be larger than the buffer.
    /// </summary>
    public int GetRecursiveAliases(Span<(string Name, TextPosition Position, TextPosition AnchorPosition)> buffer)
    {
        if (_recursiveAliases == null)
            return 0;

        var count = Math.Min(_recursiveAliases.Count, buffer.Length);
        for (int i = 0; i < count; i++)
            buffer[i] = _recursiveAliases[i];
        return _recursiveAliases.Count;
    }

    /// <summary>
    /// Converts a UTF-8 byte offset in <see cref="_source"/> to a 1-based line / column position.
    /// Used by the parser core via <see cref="IYamlStreamReader.ComputePositionFromOffset"/> to derive
    /// accurate positions from <see cref="GetScalarSlice"/> offsets, which are more reliable than
    /// VYaml's <see cref="YamlParser.CurrentMark"/> (which advances to the next token for scalars).
    /// </summary>
    public TextPosition ComputePositionFromOffset(int offset)
        => _isReplaying ? _replayPositionCursor.Locate(_source.Span, offset) : _positionCursor.Locate(_source.Span, offset);

    /// <summary>
    /// Locates the `&amp;name` anchor tag in the source bytes. Returns the position of the `&amp;` character.
    /// Falls back to <see cref="CurrentStart"/> if not found.
    /// </summary>
    private TextPosition ResolveAnchorPosition(string anchorName)
    {
        var offset = FindNodeProperty((byte)'&', anchorName, _parser.CurrentMark.Position);
        return offset < 0 ? CurrentStart : ComputePositionFromOffset(offset);
    }

    /// <summary>The position of the alias of the current event.</summary>
    private TextPosition AliasStart() =>
        _aliasOffset >= 0 ? ComputePositionFromOffset(_aliasOffset) : ResolveAliasStart(_parser.CurrentMark.Position);

    /// <summary>
    /// Finds the anchor or alias <paramref name="name"/> behind <paramref name="indicator"/> in the source, from the last
    /// scalar or the last anchor or alias, to <paramref name="searchEnd"/>. Returns its offset, or -1.
    /// </summary>
    private int FindNodeProperty(byte indicator, string name, int searchEnd)
    {
        // A collection has no scalar that moves _scalarSliceCursor, so the search also starts behind the last anchor or
        // alias, which can have the same name or a longer one.
        var source = _source.Span;
        var last = Math.Min(searchEnd, source.Length) - 1 - name.Length;
        var start = Math.Max(_scalarSliceCursor, _propertyCursor);
        for (var i = start; i <= last; i++)
        {
            if (source[i] == (byte)'#' || (source[i] == (byte)'%' && start == 0 && ScalarSourceText.IsLineStart(source, i)))
            {
                // A comment or a directive can hold the same text. The reader starts a comment at a number sign between tokens,
                // also with no white space before it. A directive is before the document, so only a search from the start of
                // the source skips a line that starts with a percent sign.
                var lineEnd = source[i..].IndexOfAny((byte)'\r', (byte)'\n');
                i = lineEnd < 0 ? source.Length : i + lineEnd;
            }
            else if (source[i] == (byte)'!')
            {
                // A tag can hold a number sign and the indicator. A verbatim tag ends at '>' and has no white space, and another
                // tag ends at white space or a flow indicator.
                var tagEnd = i + 1 < source.Length && source[i + 1] == (byte)'<' ? source[i..].IndexOfAny("> \t\r\n"u8) : source[i..].IndexOfAny(" \t\r\n,[]{}"u8);
                i = tagEnd < 0 ? source.Length : i + tagEnd;
            }
            else if (source[i] == indicator && IsNameAt(source, i + 1, name))
            {
                _propertyCursor = i + 1 + name.Length;
                return i;
            }
        }

        return -1;
    }

    // The reader takes only ASCII bytes into an anchor name, so each byte equals its char.
    private static bool IsNameAt(ReadOnlySpan<byte> source, int offset, string name)
    {
        for (var k = 0; k < name.Length; k++)
        {
            if (source[offset + k] != name[k])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// VYaml may advance its scanner past a <c>*alias</c> token, so <see cref="YamlParser.CurrentMark"/>
    /// points at the next token instead of the alias indicator. This helper scans backward for the
    /// <c>*</c> character that starts the alias reference and returns the corrected position.
    /// </summary>
    private TextPosition ResolveAliasStart(int markPosition)
    {
        var source = _source.Span;
        if (markPosition <= 0 || markPosition > source.Length)
            return ComputePositionFromOffset(Math.Max(0, Math.Min(markPosition, source.Length - 1)));

        // If already at '*', position is correct.
        if (markPosition < source.Length && source[markPosition] == (byte)'*')
            return ComputePositionFromOffset(markPosition);

        // Scan backward for '*' (alias indicator), limiting to 120 bytes.
        for (var i = markPosition - 1; i >= 0 && i > markPosition - 120; i--)
        {
            if (source[i] == (byte)'*')
                return ComputePositionFromOffset(i);
        }

        // Fallback: use the original mark position.
        return ComputePositionFromOffset(markPosition);
    }

    /// <summary>
    /// VYaml advances its scanner past an empty scalar to the next meaningful token, so
    /// <see cref="YamlParser.CurrentMark"/> for an empty-scalar event points at that next token.
    /// This helper walks backward through <see cref="_source"/> from <paramref name="nextTokenPosition"/>,
    /// skips whitespace/newlines, and ? if it finds an adjacent pair of matching quotes ('''' or &quot;&quot;) ?
    /// returns the offset of the opening quote.  Otherwise it returns the backward-walked position.
    /// <para>
    /// When VYaml's mark has advanced past the next key's <c>key:</c> separator (common for null
    /// scalars like <c>permissions:\n    runs-on: value</c>), the initial whitespace scan stops at
    /// that colon without crossing a newline.  We detect this in two ways:
    /// <list type="number">
    /// <item>The colon has a value on the same line (e.g. <c>runs-on: ubuntu-latest</c>).</item>
    /// <item>The colon is on a different line than <see cref="_scalarSliceCursor"/>
    ///        (e.g. <c>jobs:</c> with a mapping value on the next line).</item>
    /// </list>
    /// In both cases we skip the entire <c>key:</c> pattern and repeat.
    /// </para>
    /// </summary>
    private int ResolveEmptyScalarStart(int nextTokenPosition)
    {
        var source = _source.Span;
        var pos = nextTokenPosition;
        if (pos > source.Length)
        {
            pos = source.Length;
        }

        // Walk backward past trailing whitespace and line endings, tracking newline crossings.
        var crossedNewline = false;
        while (pos > 0 && source[pos - 1] is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r')
        {
            if (source[pos - 1] is (byte)'\n' or (byte)'\r')
                crossedNewline = true;
            pos--;
        }

        // If the initial whitespace scan found no whitespace at all, VYaml's mark may be
        // positioned inside the next token (e.g. at the ':' of "steps:" after a null mapping
        // value). Walk backward past the token characters and then through whitespace/newlines
        // to locate the empty scalar's actual line.
        if (pos == nextTokenPosition && pos > 0
            && source[pos - 1] is not ((byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r'))
        {
            while (pos > 0 && source[pos - 1] is not ((byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r'))
                pos--;
            while (pos > 0 && source[pos - 1] is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r')
            {
                if (source[pos - 1] is (byte)'\n' or (byte)'\r')
                    crossedNewline = true;
                pos--;
            }
        }

        // If the whitespace scan did NOT cross a newline and we stopped at a ':', VYaml's mark
        // may have landed right after the next key's colon.
        // Two detection strategies:
        //   (a) The colon has non-whitespace content before the next newline (inline value).
        //   (b) There is a newline between _scalarSliceCursor and the colon, meaning the colon
        //       is on a different source line than the previous key we parsed (the one whose
        //       null value we are resolving).
        if (!crossedNewline && pos > 0 && source[pos - 1] == (byte)':')
        {
            var colonPos = pos - 1;
            var isNextKeyColon = false;

            // Strategy (a): colon has inline value
            for (var i = pos; i < source.Length; i++)
            {
                var b = source[i];
                if (b is (byte)'\n' or (byte)'\r') break;
                if (b is not ((byte)' ' or (byte)'\t'))
                {
                    isNextKeyColon = true;
                    break;
                }
            }

            // Strategy (b): newline between cursor and colon position
            if (!isNextKeyColon)
            {
                for (var i = _scalarSliceCursor; i < colonPos; i++)
                {
                    if (source[i] is (byte)'\n')
                    {
                        isNextKeyColon = true;
                        break;
                    }
                }
            }

            if (isNextKeyColon)
            {
                pos--; // skip ':'
                // Skip backward past the key name.
                while (pos > 0 && source[pos - 1] is not ((byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r'))
                    pos--;
                // Skip whitespace/newlines again.
                while (pos > 0 && source[pos - 1] is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r')
                    pos--;
            }
        }

        // If we stopped at a '-' (YAML block sequence indicator), speculatively skip over it
        // to look for quotes (e.g. - '' or - ""). If no quotes are found, the '-' is the
        // sequence indicator for this null entry ? return the position right after it.
        if (pos > 0 && source[pos - 1] == (byte)'-')
        {
            var afterDash = pos;
            pos--;
            while (pos > 0 && source[pos - 1] is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r')
            {
                pos--;
            }

            // Check for '' or "" before the dash
            if (pos >= 2
                && source[pos - 1] == source[pos - 2]
                && source[pos - 1] is (byte)'\'' or (byte)'"')
            {
                return pos - 2;
            }

            // No quotes found; return position right after the '-'.
            return afterDash;
        }

        // Check for '' (two single-quotes) or "" (two double-quotes) immediately before pos.
        if (pos >= 2
            && source[pos - 1] == source[pos - 2]
            && source[pos - 1] is (byte)'\'' or (byte)'"')
        {
            return pos - 2;  // offset of the opening quote
        }

        // Check for explicit YAML null text ("null", "~", "Null", "NULL") that the backward
        // scan stopped right after. Return the start of the null keyword instead of the end.
        if (pos >= 4)
        {
            var s = source.Slice(pos - 4, 4);
            if ((s[0] == (byte)'n' && s[1] == (byte)'u' && s[2] == (byte)'l' && s[3] == (byte)'l')
                || (s[0] == (byte)'N' && s[1] == (byte)'u' && s[2] == (byte)'l' && s[3] == (byte)'l')
                || (s[0] == (byte)'N' && s[1] == (byte)'U' && s[2] == (byte)'L' && s[3] == (byte)'L'))
            {
                if (pos - 4 == 0 || source[pos - 5] is (byte)' ' or (byte)'\t' or (byte)'-')
                    return pos - 4;
            }
        }

        if (pos >= 1 && source[pos - 1] == (byte)'~'
            && (pos - 1 == 0 || source[pos - 2] is (byte)' ' or (byte)'\t' or (byte)'-'))
        {
            return pos - 1;
        }

        return pos;
    }

    private static YamlEventKind MapEventKind(ParseEventType vt)
    {
        return vt switch
        {
            ParseEventType.StreamStart => YamlEventKind.StreamStart,
            ParseEventType.StreamEnd => YamlEventKind.StreamEnd,
            ParseEventType.DocumentStart => YamlEventKind.DocumentStart,
            ParseEventType.DocumentEnd => YamlEventKind.DocumentEnd,
            ParseEventType.MappingStart => YamlEventKind.MappingStart,
            ParseEventType.MappingEnd => YamlEventKind.MappingEnd,
            ParseEventType.SequenceStart => YamlEventKind.SequenceStart,
            ParseEventType.SequenceEnd => YamlEventKind.SequenceEnd,
            ParseEventType.Scalar => YamlEventKind.Scalar,
            ParseEventType.Alias => YamlEventKind.Alias,
            _ => YamlEventKind.None,
        };
    }

    private static ParseEventType MapEventKind(YamlEventKind kind)
    {
        return kind switch
        {
            YamlEventKind.StreamStart => ParseEventType.StreamStart,
            YamlEventKind.StreamEnd => ParseEventType.StreamEnd,
            YamlEventKind.DocumentStart => ParseEventType.DocumentStart,
            YamlEventKind.DocumentEnd => ParseEventType.DocumentEnd,
            YamlEventKind.MappingStart => ParseEventType.MappingStart,
            YamlEventKind.MappingEnd => ParseEventType.MappingEnd,
            YamlEventKind.SequenceStart => ParseEventType.SequenceStart,
            YamlEventKind.SequenceEnd => ParseEventType.SequenceEnd,
            YamlEventKind.Scalar => ParseEventType.Scalar,
            YamlEventKind.Alias => ParseEventType.Alias,
            _ => ParseEventType.Nothing,
        };
    }
}

/// <summary>
/// Snapshot of a single YAML event captured during anchor recording.
/// Used by <see cref="VYamlStreamAdapter"/> to replay alias-referenced content.
/// </summary>
internal struct AnchorEvent
{
    public YamlEventKind Kind;
    // Scalar data (null for non-scalar events)
    public byte[]? ScalarBytes;
    public Utf8Slice Slice;
    public ScalarTag Tag;
    public bool IsQuoted;
    public bool ExplicitNull;
    // Source position (from the anchor definition site)
    public TextPosition Start;
    // Alias only: the index of the first event of its node, or -1 for a recursive alias
    public int AliasedIndex;
}
