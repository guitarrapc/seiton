using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using VYaml.Parser;

namespace Seiton.Core.Parsing;

internal ref struct VYamlStreamAdapter : IYamlStreamReader
{
    private YamlParser _parser;
    private readonly Memory<byte> _source;
    private int _scalarSliceCursor;

    // Anchor/alias resolution state (all null/false until first anchor is encountered)
    private Dictionary<int, List<AnchorEvent>>? _anchorStore;    // anchor id �� recorded events
    private List<AnchorEvent>? _currentRecording;                // non-null while inside an anchor
    private int _recordingId;                                    // anchor id being recorded
    private int _recordingDepth;                                 // nesting depth inside anchor
    private Queue<AnchorEvent>? _pendingReplays;                 // events queued for alias replay
    private bool _isReplaying;                                   // true when serving a virtual event
    private AnchorEvent _virtualCurrent;                         // current event when _isReplaying

    // Anchor usage tracking for unused-anchor detection
    private Dictionary<int, (string Name, TextPosition Position)>? _definedAnchors;  // anchor id �� (name, position)
    private HashSet<int>? _referencedAnchorIds;                                       // anchor ids used by aliases
    private List<(string Name, TextPosition Position, TextPosition AnchorPosition)>? _recursiveAliases;            // recursive alias occurrences
    private List<(int Id, List<AnchorEvent> Events, int Depth)>? _nestedRecordings;  // nested anchors inside outer recording

    private bool _poolReturned;

    /// <summary>Creates a new adapter wrapping the given UTF-8 YAML bytes for pull-based parsing.</summary>
    public VYamlStreamAdapter(Memory<byte> bytes)
    {
        _source = bytes;
        _scalarSliceCursor = 0;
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
        (_pendingReplays == null || _pendingReplays.Count == 0) && !_isReplaying && _parser.End;

    public TextPosition CurrentStart
    {
        get
        {
            if (_isReplaying)
                return _virtualCurrent.Start;

            var mark = _parser.CurrentMark;
            // VYaml's CurrentMark for scalars advances past the token to the next token's
            // position rather than staying at the scalar itself. For empty/null scalars, use
            // the backward-scan helper. For non-empty scalars, locate the content in source
            // bytes by searching backward from the mark position.
            if (_parser.CurrentEventType == ParseEventType.Scalar)
            {
                if (_parser.IsNullScalar())
                {
                    // Implicit null ? backward-scan from next token.
                    var correctedOffset = ResolveEmptyScalarStart(mark.Position);
                    return ComputeTextPositionFromOffset(_source.Span, correctedOffset);
                }

                if (_parser.GetScalarAsUtf8().Length == 0)
                {
                    var correctedOffset = ResolveEmptyScalarStart(mark.Position);
                    return ComputeTextPositionFromOffset(_source.Span, correctedOffset);
                }

                // Non-empty scalar: mark may point past the scalar. Search backward for the content.
                return ResolveNonEmptyScalarStart(mark.Position);
            }

            // VYaml's CurrentMark for aliases may advance past the *alias token.
            // Scan backward for the '*' alias indicator to get the correct position.
            if (_parser.CurrentEventType == ParseEventType.Alias)
            {
                return ResolveAliasStart(mark.Position);
            }

            return new TextPosition(mark.Position, mark.Line, mark.Col);
        }
    }

    public TextPosition CurrentEnd => CurrentStart;

    public bool Read()
    {
        // Case 1: Pending replay events from alias resolution ? serve the next one.
        if (_pendingReplays is { Count: > 0 })
        {
            _virtualCurrent = _pendingReplays.Dequeue();
            _isReplaying = true;
            // If inside a recording (alias-within-anchor), track depth.
            if (_currentRecording != null)
            {
                _currentRecording.Add(_virtualCurrent);
                ForwardToNestedRecordings(_virtualCurrent);
                TrackAnchorDepth(_virtualCurrent.Kind);
            }
            return true;
        }
        _isReplaying = false;

        if (!_parser.Read())
            return false;

        var eventType = _parser.CurrentEventType;

        // Case 2: Alias event ? resolve and replay anchor events.
        if (eventType == ParseEventType.Alias)
        {
            if (_parser.TryGetCurrentAnchor(out var aliasAnchor)
                && _anchorStore != null
                && _anchorStore.TryGetValue(aliasAnchor.Id, out var snapshots)
                && snapshots.Count > 0)
            {
                // Track alias reference for unused-anchor detection
                _referencedAnchorIds ??= new HashSet<int>();
                _referencedAnchorIds.Add(aliasAnchor.Id);

                _pendingReplays ??= new Queue<AnchorEvent>();
                for (int i = 1; i < snapshots.Count; i++)
                    _pendingReplays.Enqueue(snapshots[i]);
                _virtualCurrent = snapshots[0];
                _isReplaying = true;
                // Record snap[0] if inside a recording.
                // snap[1..n] will be recorded individually in Case 1 as they are dequeued,
                // so we must NOT bulk-add them here (that would double-add them).
                if (_currentRecording != null)
                {
                    _currentRecording.Add(_virtualCurrent);
                    TrackAnchorDepth(_virtualCurrent.Kind);
                }
                return true;
            }
            // Unresolvable alias: surface as-is so the parser can emit an error.
            // When we reach this path and _currentRecording is active, the alias references an
            // anchor that hasn't finished recording ? this is a recursive self-reference.
            // (Truly undefined anchors cause VYaml to throw before reaching here.)
            if (_currentRecording != null && _parser.TryGetCurrentAnchor(out var unresolvableAnchor))
            {
                _recursiveAliases ??= new List<(string, TextPosition, TextPosition)>();
                var mark = _parser.CurrentMark;
                var anchorPos = _definedAnchors != null && _definedAnchors.TryGetValue(unresolvableAnchor.Id, out var anchorEntry)
                    ? anchorEntry.Position
                    : default;
                // VYaml's CurrentMark for aliases may advance past the *alias token.
                // Scan backward in source bytes for the '*' alias indicator to get the correct position.
                var aliasPos = ResolveAliasStart(mark.Position);
                _recursiveAliases.Add((unresolvableAnchor.Name.ToString(), aliasPos, anchorPos));

                // Mark the anchor as referenced so it's not reported as unused
                _referencedAnchorIds ??= new HashSet<int>();
                _referencedAnchorIds.Add(unresolvableAnchor.Id);
            }
            // Record an Alias placeholder into the current recording (if any) so that the
            // stored event sequence remains structurally complete and can be replayed correctly.
            if (_currentRecording != null)
            {
                _currentRecording.Add(new AnchorEvent { Kind = YamlEventKind.Alias });
                // Alias is a leaf node ? _recordingDepth does not change.
            }
            return true;
        }

        // Case 3: Normal non-alias event.
        // Start recording if:
        //   1. This event carries an anchor that we have not yet recorded.
        //   2. No recording is already in progress.
        //   3. The event is an "opener" (Scalar, MappingStart, SequenceStart).
        //      VYaml keeps TryGetCurrentAnchor() returning the LAST seen anchor ID for ALL
        //      subsequent events (including MappingEnd, SequenceEnd, etc.), so we must
        //      restrict new recordings to opener events only to avoid mis-attributing anchor
        //      IDs to closer events and producing broken/overwritten recordings.
        bool hasAnchor = _parser.TryGetCurrentAnchor(out var currentAnchor);
        var currentKind = MapEventKind(eventType);
        bool isAnchorOpener = currentKind is YamlEventKind.Scalar
            or YamlEventKind.MappingStart or YamlEventKind.SequenceStart;
        if (hasAnchor && _currentRecording == null && isAnchorOpener
            && (_anchorStore == null || !_anchorStore.ContainsKey(currentAnchor.Id)))
        {
            _currentRecording = new List<AnchorEvent>(16);
            _recordingId = currentAnchor.Id;
            _recordingDepth = 0;

            // Track anchor definition for unused-anchor detection
            _definedAnchors ??= new Dictionary<int, (string Name, TextPosition Position)>();
            var anchorPos = ResolveAnchorPosition(currentAnchor.Name.ToString());
            _definedAnchors[currentAnchor.Id] = (currentAnchor.Name.ToString(), anchorPos);
        }

        if (_currentRecording != null)
        {
            var snapshot = SnapshotCurrentEvent(eventType);
            _currentRecording.Add(snapshot);

            // Nested anchor inside existing recording: store independently so aliases
            // to it can resolve within the same or later recordings.
            if (hasAnchor && isAnchorOpener
                && (_anchorStore == null || !_anchorStore.ContainsKey(currentAnchor.Id)))
            {
                _anchorStore ??= new Dictionary<int, List<AnchorEvent>>();
                _definedAnchors ??= new Dictionary<int, (string Name, TextPosition Position)>();
                var nestedAnchorPos = ResolveAnchorPosition(currentAnchor.Name.ToString());
                _definedAnchors[currentAnchor.Id] = (currentAnchor.Name.ToString(), nestedAnchorPos);

                if (currentKind == YamlEventKind.Scalar)
                {
                    // Scalar: single event ? store immediately.
                    _anchorStore[currentAnchor.Id] = new List<AnchorEvent> { snapshot };
                }
                else
                {
                    // Mapping/Sequence: start nested recording to capture all child events.
                    _nestedRecordings ??= new List<(int Id, List<AnchorEvent> Events, int Depth)>();
                    _nestedRecordings.Add((currentAnchor.Id, new List<AnchorEvent> { snapshot }, 1));
                }
            }

            ForwardToNestedRecordings(snapshot);

            TrackAnchorDepth(currentKind);
        }

        return true;
    }

    public void SkipHeader() => _parser.SkipAfter(ParseEventType.DocumentStart);

    public void SkipCurrentNode()
    {
        if (_isReplaying)
        {
            // Drain the composite virtual node's events from the replay queue.
            if (_virtualCurrent.Kind is YamlEventKind.SequenceStart or YamlEventKind.MappingStart)
            {
                var depth = 1;
                while (_pendingReplays is { Count: > 0 } && depth > 0)
                {
                    var e = _pendingReplays.Dequeue();
                    if (e.Kind is YamlEventKind.SequenceStart or YamlEventKind.MappingStart) depth++;
                    else if (e.Kind is YamlEventKind.SequenceEnd or YamlEventKind.MappingEnd) depth--;
                }
            }
            // After draining (or for a leaf), advance to the next virtual event so that
            // CurrentKind reflects the event immediately following the skipped node.
            // If the queue still has events, keep _isReplaying=true with the new current;
            // otherwise end replay so the next Read() pulls from the real VYaml parser.
            if (_pendingReplays is { Count: > 0 })
            {
                _virtualCurrent = _pendingReplays.Dequeue();
                // _isReplaying stays true ? there is a new current virtual event.
            }
            else
            {
                // Replay is exhausted. If the underlying VYaml parser is still positioned
                // at the Alias event that triggered this replay, advance it so that
                // CurrentKind reflects the event immediately following the Alias
                // (the same post-skip invariant that VYaml's SkipCurrentNode upholds
                // for every non-Alias node type).
                if (_parser.CurrentEventType == ParseEventType.Alias)
                    _parser.Read();
                _isReplaying = false;
            }
            return;
        }
        // VYaml's SkipCurrentNode throws for Alias events (the event is already consumed by
        // Read() and the parser state machine cannot advance from it). An Alias is a leaf node,
        // so we advance manually ? same effective behavior as SkipCurrentNode on a scalar leaf.
        if (_parser.CurrentEventType == ParseEventType.Alias)
        {
            if (_parser.Read() && _currentRecording != null)
            {
                // Snapshot the event we just advanced to so the recording stays structurally
                // faithful (mirrors what Read() does for every non-alias event).
                var snapshot = SnapshotCurrentEvent(_parser.CurrentEventType);
                _currentRecording.Add(snapshot);
                ForwardToNestedRecordings(snapshot);
                TrackAnchorDepth(snapshot.Kind);
            }
            return;
        }
        _parser.SkipCurrentNode();
    }

    public void SkipAfter(YamlEventKind kind) => _parser.SkipAfter(MapEventKind(kind));

    public ReadOnlySpan<byte> GetScalarUtf8() =>
        _isReplaying
            ? (_virtualCurrent.ScalarBytes is { } b ? b.AsSpan() : ReadOnlySpan<byte>.Empty)
            : _parser.IsNullScalar() ? ReadOnlySpan<byte>.Empty : _parser.GetScalarAsUtf8();

    public Utf8Slice GetScalarSlice()
    {
        if (_isReplaying)
            return _virtualCurrent.Slice;

        if (_parser.IsNullScalar())
        {
            var emptyStart = _scalarSliceCursor <= _source.Length ? _scalarSliceCursor : _source.Length;
            return new Utf8Slice(emptyStart, 0);
        }

        var utf8 = _parser.GetScalarAsUtf8();
        var cursor = _scalarSliceCursor;
        var slice = ResolveScalarSliceByValue(utf8);

        // The search above looks for the decoded bytes. A quoted scalar written with escapes does
        // not hold them, so the search lands on later text or on the next token. Such a scalar
        // starts before that position, and is found by matching its source text instead.
        if (utf8.Length > 0 && TryResolveEscapedQuotedScalar(utf8, cursor, slice.Offset, out var escapedStart, out var escapedLength))
        {
            _scalarSliceCursor = escapedStart + escapedLength;

            // A slice can only show bytes that are in the source. When the scalar's own text
            // holds the decoded value ("feature\\" holds `feature\`), that part is the slice.
            // Otherwise the slice is the source text, escapes included.
            var valueInText = _source.Span.Slice(escapedStart, escapedLength).IndexOf(utf8);
            return valueInText >= 0
                ? new Utf8Slice(escapedStart + valueInText, utf8.Length)
                : new Utf8Slice(escapedStart, escapedLength);
        }

        return slice;
    }

    private Utf8Slice ResolveScalarSliceByValue(ReadOnlySpan<byte> utf8)
    {
        if (utf8.IndexOf((byte)'\n') >= 0
            && TryResolveNormalizedSlice(utf8, out var normalizedStart, out var normalizedLength))
        {
            _scalarSliceCursor = normalizedStart + normalizedLength;
            return new Utf8Slice(normalizedStart, normalizedLength);
        }

        if (_parser.TryGetScalarAsSpan(out var raw) && TryResolveRawStart(raw, out var rawStart))
        {
            _scalarSliceCursor = rawStart + raw.Length;
            return new Utf8Slice(rawStart, raw.Length);
        }

        if (utf8.Length == 0)
        {
            // For empty scalars, return the current cursor position without advancing it.
            // CurrentStart handles the backward-scan for accurate position reporting of empty scalars.
            var emptyStart = _scalarSliceCursor <= _source.Length ? _scalarSliceCursor : _source.Length;
            return new Utf8Slice(emptyStart, 0);
        }

        var source = _source.Span;
        var start = -1;
        if (_scalarSliceCursor <= source.Length - utf8.Length)
        {
            var searchStart = _scalarSliceCursor;
            while (searchStart <= source.Length - utf8.Length)
            {
                var idx = source[searchStart..].IndexOf(utf8);
                if (idx < 0) break;
                var candidate = searchStart + idx;
                if (!IsInsideYamlComment(source, candidate))
                {
                    start = candidate;
                    break;
                }
                searchStart = candidate + 1;
            }
        }

        if (start < 0)
        {
            // Last resort before mark fallback: try normalized-slice resolution for folded
            // block scalars with strip chomping (>-) where normalized value has no \n but
            // source does (fold points produce spaces in normalized, newlines in source).
            if (utf8.Length > 0 && TryResolveNormalizedSlice(utf8, out var foldedStart, out var foldedLength))
            {
                _scalarSliceCursor = foldedStart + foldedLength;
                return new Utf8Slice(foldedStart, foldedLength);
            }

            // Brute-force scan: when anchor-based resolution fails (fold point within
            // anchor window makes anchor unmatchable), scan forward from cursor trying
            // TryMeasureSourceLength at each candidate matching the first byte.
            if (utf8.Length > 0 && TryBruteForceScan(utf8, source, out var bfStart, out var bfLength))
            {
                _scalarSliceCursor = bfStart + bfLength;
                return new Utf8Slice(bfStart, bfLength);
            }

            var mark = _parser.CurrentMark;
            var maxStart = source.Length - utf8.Length;
            if (maxStart < 0)
            {
                maxStart = 0;
            }

            start = mark.Position;
            if (start < 0)
            {
                start = 0;
            }
            else if (start > maxStart)
            {
                start = maxStart;
            }
        }

        _scalarSliceCursor = start + utf8.Length;
        return new Utf8Slice(start, utf8.Length);
    }

    private bool TryResolveNormalizedSlice(ReadOnlySpan<byte> utf8, out int start, out int length)
    {
        start = 0;
        length = 0;

        var source = _source.Span;
        if (utf8.Length == 0 || source.Length < utf8.Length)
        {
            return false;
        }

        var anchorLength = utf8.IndexOf((byte)'\n');
        if (anchorLength < 0)
        {
            anchorLength = utf8.Length;
        }

        if (anchorLength == 0)
        {
            anchorLength = Math.Min(utf8.Length, 32);
        }

        anchorLength = Math.Min(anchorLength, 32);
        var anchor = utf8[..anchorLength];

        if (TryResolveNormalizedSliceFrom(_scalarSliceCursor, source, anchor, utf8, out start, out length))
        {
            return true;
        }

        return _scalarSliceCursor > 0
            && TryResolveNormalizedSliceFrom(0, source, anchor, utf8, out start, out length);
    }

    private bool TryResolveNormalizedSliceFrom(int searchStart, ReadOnlySpan<byte> source, ReadOnlySpan<byte> anchor, ReadOnlySpan<byte> utf8, out int start, out int length)
    {
        start = 0;
        length = 0;

        if (anchor.Length == 0 || searchStart < 0 || searchStart > source.Length - anchor.Length)
        {
            return false;
        }

        var relativeStart = 0;
        var searchSpan = source[searchStart..];
        while (relativeStart <= searchSpan.Length - anchor.Length)
        {
            var next = searchSpan[relativeStart..].IndexOf(anchor);
            if (next < 0)
            {
                return false;
            }

            var candidate = searchStart + relativeStart + next;
            var lineIndentWidth = CountLineIndent(source, candidate);
            if (TryMeasureSourceLength(candidate, utf8, lineIndentWidth, out length))
            {
                start = candidate;
                return true;
            }

            relativeStart += next + 1;
        }

        return false;
    }

    private bool TryBruteForceScan(ReadOnlySpan<byte> utf8, ReadOnlySpan<byte> source, out int start, out int length)
    {
        start = 0;
        length = 0;

        var firstByte = utf8[0];
        var searchStart = _scalarSliceCursor;
        if (searchStart < 0) searchStart = 0;

        for (var pos = searchStart; pos <= source.Length - utf8.Length; pos++)
        {
            if (source[pos] != firstByte) continue;
            if (IsInsideYamlComment(source, pos)) continue;

            var lineIndentWidth = CountLineIndent(source, pos);
            if (TryMeasureSourceLength(pos, utf8, lineIndentWidth, out length))
            {
                start = pos;
                return true;
            }
        }

        return false;
    }

    private static int CountLineIndent(ReadOnlySpan<byte> source, int contentStart)
    {
        var lineStart = contentStart;
        while (lineStart > 0)
        {
            var b = source[lineStart - 1];
            if (b is (byte)'\n' or (byte)'\r')
            {
                break;
            }

            lineStart--;
        }

        var indentWidth = 0;
        for (var index = lineStart; index < contentStart; index++)
        {
            var b = source[index];
            if (b is not ((byte)' ' or (byte)'\t'))
            {
                return 0;
            }

            indentWidth++;
        }

        return indentWidth;
    }

    private bool TryMeasureSourceLength(int start, ReadOnlySpan<byte> utf8, int lineIndentWidth, out int length)
    {
        length = 0;

        var source = _source.Span;
        if ((uint)start >= (uint)source.Length)
        {
            return false;
        }

        var sourceIndex = start;
        var atLineStart = false;
        for (var valueIndex = 0; valueIndex < utf8.Length; valueIndex++)
        {
            if (atLineStart)
            {
                var skipped = 0;
                while (skipped < lineIndentWidth
                    && sourceIndex < source.Length
                    && (source[sourceIndex] == (byte)' ' || source[sourceIndex] == (byte)'\t'))
                {
                    sourceIndex++;
                    skipped++;
                }

                atLineStart = false;
            }

            if (sourceIndex >= source.Length)
            {
                // At source EOF, trailing newlines from block scalar clip chomping are allowed.
                for (var k = valueIndex; k < utf8.Length; k++)
                {
                    if (utf8[k] != (byte)'\n') return false;
                }

                length = sourceIndex - start;
                return true;
            }

            var valueByte = utf8[valueIndex];
            if (valueByte == (byte)'\n')
            {
                if (source[sourceIndex] == (byte)'\r')
                {
                    if (sourceIndex + 1 >= source.Length || source[sourceIndex + 1] != (byte)'\n')
                    {
                        return false;
                    }

                    sourceIndex += 2;
                    atLineStart = true;
                    continue;
                }

                if (source[sourceIndex] != (byte)'\n')
                {
                    return false;
                }

                sourceIndex++;
                atLineStart = true;
                continue;
            }

            if (source[sourceIndex] != valueByte)
            {
                // Folded block scalar: space in normalized value corresponds to \n + indent in source
                if (valueByte == (byte)' '
                    && (source[sourceIndex] == (byte)'\n' || source[sourceIndex] == (byte)'\r'))
                {
                    // Skip CRLF or LF
                    if (source[sourceIndex] == (byte)'\r'
                        && sourceIndex + 1 < source.Length
                        && source[sourceIndex + 1] == (byte)'\n')
                    {
                        sourceIndex += 2;
                    }
                    else
                    {
                        sourceIndex++;
                    }

                    // Skip indentation
                    var skipped = 0;
                    while (skipped < lineIndentWidth
                        && sourceIndex < source.Length
                        && (source[sourceIndex] == (byte)' ' || source[sourceIndex] == (byte)'\t'))
                    {
                        sourceIndex++;
                        skipped++;
                    }

                    atLineStart = false;
                    continue;
                }

                return false;
            }

            sourceIndex++;
        }

        length = sourceIndex - start;
        return true;
    }

    private bool TryResolveRawStart(ReadOnlySpan<byte> raw, out int start)
    {
        if (raw.Length == 0)
        {
            start = _scalarSliceCursor <= _source.Length ? _scalarSliceCursor : _source.Length;
            return true;
        }

        var source = _source.Span;
        if (source.Length < raw.Length)
        {
            start = 0;
            return false;
        }

        if (_scalarSliceCursor <= source.Length - raw.Length)
        {
            var searchStart = _scalarSliceCursor;
            while (searchStart <= source.Length - raw.Length)
            {
                var offsetFromCursor = source[searchStart..].IndexOf(raw);
                if (offsetFromCursor < 0) break;
                var candidate = searchStart + offsetFromCursor;
                if (!IsInsideYamlComment(source, candidate))
                {
                    start = candidate;
                    return true;
                }
                searchStart = candidate + 1;
            }
        }

        var searchFromStart = 0;
        while (searchFromStart <= source.Length - raw.Length)
        {
            var offsetFromStart = source[searchFromStart..].IndexOf(raw);
            if (offsetFromStart < 0) break;
            var candidate = searchFromStart + offsetFromStart;
            if (!IsInsideYamlComment(source, candidate))
            {
                start = candidate;
                return true;
            }
            searchFromStart = candidate + 1;
        }

        start = 0;
        return false;
    }

    /// <summary>
    /// Returns true when the byte at <paramref name="offset"/> is inside a YAML comment
    /// (i.e. preceded by an unquoted '#' on the same line).
    /// </summary>
    private static bool IsInsideYamlComment(ReadOnlySpan<byte> source, int offset)
    {
        // Walk backward to the start of the line looking for '#'.
        // This is a simplified heuristic: it does not track quoted regions, but YAML comments
        // cannot appear inside quoted scalars so this is accurate for the fallback search path
        // (which only runs when TryGetScalarAsSpan and TryResolveNormalizedSlice both failed).
        for (var i = offset - 1; i >= 0; i--)
        {
            var ch = source[i];
            if (ch == (byte)'\n') return false;
            if (ch == (byte)'#') return true;
        }

        return false;
    }

    public string? GetScalarString()
    {
        if (_isReplaying)
        {
            if (_virtualCurrent.ScalarBytes == null) return null;
            return System.Text.Encoding.UTF8.GetString(_virtualCurrent.ScalarBytes);
        }
        return _parser.IsNullScalar() ? null : _parser.GetScalarAsString();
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

        // Detect quoted scalars by checking the source byte before the scalar value offset.
        // VYaml strips quotes from the scalar content, so GetScalarSlice() returns the
        // content inside the quotes. The byte immediately before the content is the opening
        // quote character (' or ") for quoted scalars.
        if (_parser.CurrentEventType != ParseEventType.Scalar || _parser.IsNullScalar())
            return false;

        var utf8 = _parser.GetScalarAsUtf8();
        if (utf8.Length == 0)
            return false;

        if (_parser.TryGetScalarAsSpan(out var raw) && TryResolveRawStart(raw, out var rawStart))
        {
            // A scalar written with escapes is quoted by definition (see GetScalarSlice).
            if (TryResolveEscapedQuotedScalar(utf8, _scalarSliceCursor, rawStart, out _, out _))
            {
                return true;
            }

            if (rawStart > 0)
            {
                var c = _source.Span[rawStart - 1];
                return c == (byte)'\'' || c == (byte)'"';
            }

            return false;
        }

        return TryResolveEscapedQuotedScalar(utf8, _scalarSliceCursor, -1, out _, out _);
    }

    // Quoted scalars whose source text is not the decoded value

    /// <summary>
    /// Finds the current scalar when it is a quoted scalar whose source text differs from its
    /// decoded bytes: a double-quoted scalar with <c>\</c> escapes, or a single-quoted scalar with
    /// a doubled <c>''</c>. <paramref name="valueStart"/> is where the search for the decoded bytes
    /// landed, or negative when it found nothing. On success, <paramref name="start"/> and
    /// <paramref name="length"/> cover the text between the quotes.
    /// </summary>
    private bool TryResolveEscapedQuotedScalar(ReadOnlySpan<byte> decoded, int cursor, int valueStart, out int start, out int length)
    {
        start = 0;
        length = 0;

        // The scalar lies between the cursor and the tokenizer mark. When the decoded bytes were
        // found after the cursor, an escaped scalar opens at or before that position: the match is
        // then later text, or text inside the scalar itself (`''a` holds its decoded value `'a`).
        // Its first escape then lies before the match, or in the two bytes at its start (`"\""`).
        // A scalar that only begins with its decoded value (`"feature\\"`) is not caught here, and
        // does not need to be: the match is already the value.
        var source = _source.Span;
        var last = valueStart >= cursor ? valueStart : _parser.CurrentMark.Position;
        var quoteEnd = Math.Min(last + 1, source.Length);
        var escapeEnd = Math.Min(last + 2, source.Length);

        return cursor >= 0
            && cursor < quoteEnd
            && HasQuotedScalarEscape(source[cursor..escapeEnd])
            && TryFindEscapedQuotedScalar(source, cursor, quoteEnd, decoded, out start, out length);
    }

    // Every scalar passes through this check, so it must stay cheap: one scan over the few bytes
    // between two scalars, and more only when those bytes hold a backslash or a single quote.
    private static bool HasQuotedScalarEscape(ReadOnlySpan<byte> text)
    {
        var first = text.IndexOfAny((byte)'\\', (byte)'\'');
        if (first < 0)
        {
            return false;
        }

        var rest = text[first..];
        return rest[0] == (byte)'\\' || rest.IndexOf((byte)'\\') >= 0 || rest.IndexOf("''"u8) >= 0;
    }

    private static bool TryFindEscapedQuotedScalar(ReadOnlySpan<byte> source, int from, int to, ReadOnlySpan<byte> decoded, out int start, out int length)
    {
        start = 0;
        length = 0;

        var pos = from;
        while (pos < to)
        {
            var next = source[pos..to].IndexOfAny((byte)'"', (byte)'\'');
            if (next < 0)
            {
                return false;
            }

            pos += next;
            if (CanOpenQuotedScalar(source, pos) && TryMatchQuotedScalar(source, pos, decoded, out var closingQuote))
            {
                start = pos + 1;
                length = closingQuote - start;
                return true;
            }

            pos++;
        }

        return false;
    }

    // A quoted scalar starts a token: it follows white space or a flow or mapping indicator.
    private static bool CanOpenQuotedScalar(ReadOnlySpan<byte> source, int quote)
    {
        if (quote == 0)
        {
            return true;
        }

        return source[quote - 1] is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r' or (byte)'[' or (byte)'{' or (byte)',' or (byte)':'
            && !IsInsideYamlComment(source, quote);
    }

    /// <summary>
    /// Walks the quoted scalar that opens at <paramref name="quote"/> and compares what it decodes
    /// to with <paramref name="decoded"/>. The decoded bytes come from the YAML parser, so a
    /// spelling this walk does not understand fails the comparison instead of producing a wrong
    /// location.
    /// </summary>
    private static bool TryMatchQuotedScalar(ReadOnlySpan<byte> source, int quote, ReadOnlySpan<byte> decoded, out int closingQuote)
    {
        closingQuote = 0;
        var quoteChar = source[quote];
        var doubleQuoted = quoteChar == (byte)'"';
        Span<byte> escaped = stackalloc byte[4];
        var i = quote + 1;
        var j = 0;
        while (i < source.Length)
        {
            var b = source[i];
            if (b == quoteChar)
            {
                if (doubleQuoted || i + 1 >= source.Length || source[i + 1] != quoteChar)
                {
                    closingQuote = i;
                    return j == decoded.Length;
                }

                // '' is one quote.
                if (j >= decoded.Length || decoded[j] != quoteChar)
                {
                    return false;
                }

                i += 2;
                j++;
                continue;
            }

            if (b == (byte)'\\' && doubleQuoted)
            {
                if (i + 1 >= source.Length)
                {
                    return false;
                }

                if (source[i + 1] is (byte)'\n' or (byte)'\r')
                {
                    // An escaped line break joins the lines: the break and the next line's indent vanish.
                    i = SkipLineBreak(source, i + 1);
                    while (i < source.Length && source[i] is (byte)' ' or (byte)'\t')
                    {
                        i++;
                    }

                    continue;
                }

                if (!TryDecodeEscape(source, i + 1, escaped, out var consumed, out var written)
                    || !decoded[j..].StartsWith(escaped[..written]))
                {
                    return false;
                }

                i += 1 + consumed;
                j += written;
                continue;
            }

            if (b is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r')
            {
                var runEnd = i;
                var lineBreaks = 0;
                while (runEnd < source.Length && source[runEnd] is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r')
                {
                    if (source[runEnd] == (byte)'\n')
                    {
                        lineBreaks++;
                    }

                    runEnd++;
                }

                if (lineBreaks == 0)
                {
                    if (!decoded[j..].StartsWith(source[i..runEnd]))
                    {
                        return false;
                    }

                    j += runEnd - i;
                    i = runEnd;
                    continue;
                }

                // Line folding: one break is a space, n breaks are n - 1 line feeds. White space
                // around the breaks is dropped.
                var foldedLength = lineBreaks == 1 ? 1 : lineBreaks - 1;
                var foldedByte = lineBreaks == 1 ? (byte)' ' : (byte)'\n';
                if (decoded.Length - j < foldedLength || decoded.Slice(j, foldedLength).IndexOfAnyExcept(foldedByte) >= 0)
                {
                    return false;
                }

                j += foldedLength;
                i = runEnd;
                continue;
            }

            if (j >= decoded.Length || decoded[j] != b)
            {
                return false;
            }

            i++;
            j++;
        }

        return false;
    }

    private static int SkipLineBreak(ReadOnlySpan<byte> source, int index)
    {
        if (source[index] == (byte)'\r' && index + 1 < source.Length && source[index + 1] == (byte)'\n')
        {
            return index + 2;
        }

        return index + 1;
    }

    /// <summary>
    /// Decodes the double-quoted escape whose character after the backslash is at
    /// <paramref name="index"/> (YAML 1.2 §5.7) into UTF-8. <c>\'</c> is not in YAML 1.2,
    /// but VYaml reads it as <c>'</c>, so it is here too.
    /// </summary>
    private static bool TryDecodeEscape(ReadOnlySpan<byte> source, int index, Span<byte> destination, out int consumed, out int written)
    {
        consumed = 1;
        written = 1;
        var codePoint = source[index] switch
        {
            (byte)'0' => 0x00,
            (byte)'a' => 0x07,
            (byte)'b' => 0x08,
            (byte)'t' or (byte)'\t' => 0x09,
            (byte)'n' => 0x0A,
            (byte)'v' => 0x0B,
            (byte)'f' => 0x0C,
            (byte)'r' => 0x0D,
            (byte)'e' => 0x1B,
            (byte)' ' => 0x20,
            (byte)'"' => 0x22,
            (byte)'\'' => 0x27,
            (byte)'/' => 0x2F,
            (byte)'\\' => 0x5C,
            (byte)'N' => 0x85,
            (byte)'_' => 0xA0,
            (byte)'L' => 0x2028,
            (byte)'P' => 0x2029,
            _ => -1,
        };

        if (codePoint < 0)
        {
            var digits = source[index] switch
            {
                (byte)'x' => 2,
                (byte)'u' => 4,
                (byte)'U' => 8,
                _ => 0,
            };

            if (digits == 0
                || source.Length - (index + 1) < digits
                || !Utf8Parser.TryParse(source.Slice(index + 1, digits), out uint parsed, out var parsedLength, 'x')
                || parsedLength != digits)
            {
                return false;
            }

            codePoint = (int)parsed;
            consumed = 1 + digits;

            // Two \u escapes can spell one character as a surrogate pair.
            var low = index + consumed;
            if (digits == 4
                && char.IsHighSurrogate((char)parsed)
                && source.Length - low >= 6
                && source[low] == (byte)'\\'
                && source[low + 1] == (byte)'u'
                && Utf8Parser.TryParse(source.Slice(low + 2, 4), out uint lowParsed, out var lowLength, 'x')
                && lowLength == 4
                && char.IsLowSurrogate((char)lowParsed))
            {
                codePoint = char.ConvertToUtf32((char)parsed, (char)lowParsed);
                consumed += 6;
            }
        }

        return System.Text.Rune.TryCreate(codePoint, out var rune) && rune.TryEncodeToUtf8(destination, out written);
    }

    // Anchor / alias resolution helpers

    /// <summary>
    /// Snapshots the current VYaml parser event for anchor recording.
    /// Captures the <see cref="Utf8Slice"/> by peeking (save/restore cursor) so that
    /// replayed scalars carry a valid offset+length into the source buffer, and the
    /// <see cref="WorkflowParser"/> can still call <see cref="GetScalarSlice"/> normally
    /// afterwards.  When replayed, positions point to the anchor definition site, which is
    /// acceptable for our diagnostic ranges.
    /// </summary>
    private AnchorEvent SnapshotCurrentEvent(ParseEventType eventType)
    {
        var kind = MapEventKind(eventType);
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
                ScalarBytes = isNull ? [] : _parser.GetScalarAsUtf8().ToArray(),
                Slice = slice,
                Tag = GetScalarTag(),
                IsQuoted = false,
                ExplicitNull = isNull && _parser.TryGetScalarAsSpan(out _),
                Start = CurrentStart,
            };
        }
        return new AnchorEvent { Kind = kind, Start = CurrentStart };
    }

    /// <summary>
    /// Updates <see cref="_recordingDepth"/> and completes the current anchor recording when
    /// the anchor's top-level node is fully consumed.
    /// </summary>
    private void TrackAnchorDepth(YamlEventKind kind)
    {
        if (kind is YamlEventKind.SequenceStart or YamlEventKind.MappingStart)
        {
            _recordingDepth++;
        }
        else if (kind is YamlEventKind.SequenceEnd or YamlEventKind.MappingEnd)
        {
            _recordingDepth--;
            if (_recordingDepth == 0)
                CompleteAnchorRecording();
        }
        else if (kind == YamlEventKind.Scalar && _recordingDepth == 0)
        {
            CompleteAnchorRecording();
        }
    }

    private void CompleteAnchorRecording()
    {
        _anchorStore ??= new Dictionary<int, List<AnchorEvent>>();
        _anchorStore[_recordingId] = _currentRecording!;
        _currentRecording = null;
        _recordingDepth = 0;

        // Discard any nested recordings that weren't completed (shouldn't happen in well-formed YAML).
        _nestedRecordings?.Clear();
    }

    /// <summary>
    /// Forwards an event to any active nested recordings (mapping/sequence anchors inside outer recording).
    /// Completes a nested recording when its depth reaches zero.
    /// </summary>
    private void ForwardToNestedRecordings(AnchorEvent snapshot)
    {
        if (_nestedRecordings is not { Count: > 0 })
            return;

        for (var i = _nestedRecordings.Count - 1; i >= 0; i--)
        {
            var (nId, nEvents, nDepth) = _nestedRecordings[i];
            // Skip if this is the anchor opener event that was already added when the nested recording started.
            if (nEvents.Count == 1 && nDepth == 1
                && nEvents[0].Kind == snapshot.Kind && nEvents[0].Start == snapshot.Start)
                continue;
            nEvents.Add(snapshot);
            if (snapshot.Kind is YamlEventKind.SequenceStart or YamlEventKind.MappingStart)
                nDepth++;
            else if (snapshot.Kind is YamlEventKind.SequenceEnd or YamlEventKind.MappingEnd)
            {
                nDepth--;
                if (nDepth == 0)
                {
                    _anchorStore ??= new Dictionary<int, List<AnchorEvent>>();
                    _anchorStore[nId] = nEvents;
                    _nestedRecordings.RemoveAt(i);
                    continue;
                }
            }
            _nestedRecordings[i] = (nId, nEvents, nDepth);
        }
    }

    /// <summary>
    /// Returns anchors that were defined but never referenced by an alias.
    /// Each entry contains the anchor name and the position where it was defined.
    /// Returns an empty span if all anchors are referenced or no anchors exist.
    /// </summary>
    public ReadOnlySpan<(string Name, TextPosition Position)> GetUnusedAnchors(Span<(string Name, TextPosition Position)> buffer)
    {
        if (_definedAnchors == null || _definedAnchors.Count == 0)
            return ReadOnlySpan<(string Name, TextPosition Position)>.Empty;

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
        return buffer[..Math.Min(count, buffer.Length)];
    }

    /// <summary>
    /// Returns recursive alias occurrences detected during parsing.
    /// Each entry contains the anchor name, the position where the recursive alias was found, and the anchor's declaration position.
    /// </summary>
    public ReadOnlySpan<(string Name, TextPosition Position, TextPosition AnchorPosition)> GetRecursiveAliases(Span<(string Name, TextPosition Position, TextPosition AnchorPosition)> buffer)
    {
        if (_recursiveAliases == null || _recursiveAliases.Count == 0)
            return ReadOnlySpan<(string Name, TextPosition Position, TextPosition AnchorPosition)>.Empty;

        var count = Math.Min(_recursiveAliases.Count, buffer.Length);
        for (int i = 0; i < count; i++)
            buffer[i] = _recursiveAliases[i];
        return buffer[..count];
    }

    /// <summary>
    /// Converts a UTF-8 byte offset in <see cref="_source"/> to a 1-based line / column position.
    /// Used by the parser core via <see cref="IYamlStreamReader.ComputePositionFromOffset"/> to derive
    /// accurate positions from <see cref="GetScalarSlice"/> offsets, which are more reliable than
    /// VYaml's <see cref="YamlParser.CurrentMark"/> (which advances to the next token for scalars).
    /// </summary>
    public TextPosition ComputePositionFromOffset(int offset)
        => ComputeTextPositionFromOffset(_source.Span, offset);

    /// <summary>
    /// Locates the `&amp;name` anchor tag in the source bytes by searching forward from the
    /// current scalar slice cursor. Returns the position of the `&amp;` character.
    /// Falls back to <see cref="CurrentStart"/> if not found.
    /// </summary>
    private TextPosition ResolveAnchorPosition(string anchorName)
    {
        var source = _source.Span;
        var mark = _parser.CurrentMark;
        var searchEnd = mark.Position;
        if (searchEnd > source.Length) searchEnd = source.Length;

        // Search for &anchorName in source from _scalarSliceCursor
        var anchorBytes = System.Text.Encoding.UTF8.GetBytes("&" + anchorName);
        var anchorSpan = anchorBytes.AsSpan();

        for (var i = _scalarSliceCursor; i <= searchEnd - anchorSpan.Length; i++)
        {
            if (source[i] == (byte)'&' && source.Slice(i, anchorSpan.Length).SequenceEqual(anchorSpan))
            {
                return ComputeTextPositionFromOffset(source, i);
            }
        }

        return CurrentStart;
    }

    /// <summary>
    /// For non-empty scalars, VYaml's <see cref="YamlParser.CurrentMark"/> may point past the
    /// scalar content to the next token. This helper locates the scalar content in the source
    /// by searching backward from <paramref name="markPosition"/> for the scalar bytes.
    /// For quoted scalars, the position is set to the opening quote character.
    /// </summary>
    private TextPosition ResolveNonEmptyScalarStart(int markPosition)
    {
        var source = _source.Span;
        var utf8 = _parser.GetScalarAsUtf8();

        if (utf8.Length == 0)
        {
            return ComputeTextPositionFromOffset(source, markPosition);
        }

        // Search forward from _scalarSliceCursor for the scalar content.
        var searchEnd = markPosition;
        if (searchEnd > source.Length) searchEnd = source.Length;
        var maxStart = searchEnd - utf8.Length;
        if (maxStart < 0) maxStart = 0;

        var searchFrom = _scalarSliceCursor;
        if (searchFrom > maxStart) searchFrom = 0;

        var bestStart = -1;
        for (var i = searchFrom; i <= maxStart; i++)
        {
            if (source[i] == utf8[0] && source.Slice(i, utf8.Length).SequenceEqual(utf8))
            {
                if (!IsInsideYamlComment(source, i))
                {
                    bestStart = i;
                }
            }
        }

        if (bestStart < 0)
        {
            // A quoted scalar written with escapes does not hold its decoded bytes. Take the last
            // one in the window, as the loop above does, and report its opening quote.
            var escapedQuote = -1;
            var escapedFrom = searchFrom;
            while (escapedFrom < searchEnd
                && HasQuotedScalarEscape(source[escapedFrom..searchEnd])
                && TryFindEscapedQuotedScalar(source, escapedFrom, searchEnd, utf8, out var escapedStart, out var escapedLength))
            {
                escapedQuote = escapedStart - 1;
                escapedFrom = escapedStart + escapedLength + 1;
            }

            if (escapedQuote >= 0)
            {
                return ComputeTextPositionFromOffset(source, escapedQuote);
            }

            return new TextPosition(markPosition, _parser.CurrentMark.Line, _parser.CurrentMark.Col);
        }

        // Check for a leading quote character
        if (bestStart > 0 && source[bestStart - 1] is (byte)'\'' or (byte)'"')
        {
            bestStart--;
        }

        return ComputeTextPositionFromOffset(source, bestStart);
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
            return ComputeTextPositionFromOffset(source, Math.Max(0, Math.Min(markPosition, source.Length - 1)));

        // If already at '*', position is correct.
        if (markPosition < source.Length && source[markPosition] == (byte)'*')
            return ComputeTextPositionFromOffset(source, markPosition);

        // Scan backward for '*' (alias indicator), limiting to 120 bytes.
        for (var i = markPosition - 1; i >= 0 && i > markPosition - 120; i--)
        {
            if (source[i] == (byte)'*')
                return ComputeTextPositionFromOffset(source, i);
        }

        // Fallback: use the original mark position.
        return ComputeTextPositionFromOffset(source, markPosition);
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

    private static TextPosition ComputeTextPositionFromOffset(ReadOnlySpan<byte> source, int offset)
    {
        var end = offset;
        if (end > source.Length)
        {
            end = source.Length;
        }

        var line = 1;
        var lineStart = 0;
        for (var i = 0; i < end; i++)
        {
            if (source[i] == (byte)'\n')
            {
                line++;
                lineStart = i + 1;
            }
        }

        return new TextPosition(offset, line, (end - lineStart) + 1);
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
}
