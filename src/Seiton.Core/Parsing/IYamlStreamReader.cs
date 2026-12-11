namespace Seiton.Core.Parsing;

/// <summary>Pull-based YAML event reader abstraction for the workflow parser.</summary>
public interface IYamlStreamReader
{
    /// <summary>Gets the kind of the current YAML event.</summary>
    public YamlEventKind CurrentKind { get; }

    /// <summary>Gets whether all events have been consumed.</summary>
    public bool End { get; }

    /// <summary>Advances to the next YAML event. Returns <c>false</c> when the stream is exhausted.</summary>
    public bool Read();

    /// <summary>Skips document header events (StreamStart, DocumentStart) to position at the first content event.</summary>
    public void SkipHeader();

    /// <summary>Skips the current node and all of its children.</summary>
    public void SkipCurrentNode();

    /// <summary>Returns the current scalar value as a UTF-8 byte span. Valid only when <see cref="CurrentKind"/> is <see cref="YamlEventKind.Scalar"/>, and only until the reader moves, because its buffer is used again.</summary>
    public ReadOnlySpan<byte> GetScalarUtf8();

    /// <summary>Returns the current scalar value as a zero-copy <see cref="Utf8Slice"/> into the source bytes.</summary>
    public Utf8Slice GetScalarSlice();

    /// <summary>Returns the current scalar value decoded as a <see cref="string"/>, or <c>null</c> if empty.</summary>
    public string? GetScalarString();

    /// <summary>Returns the YAML tag of the current scalar (e.g. <c>!!null</c>, <c>!!str</c>).</summary>
    public ScalarTag GetScalarTag();

    /// <summary>Returns whether the current scalar is quoted (single or double).</summary>
    public bool IsScalarQuoted();

    /// <summary>
    /// Returns <c>true</c> when the current scalar is an explicit YAML null literal
    /// (<c>null</c> or <c>~</c>), as opposed to an implicit empty value (e.g. <c>key:</c>).
    /// Both cases have <see cref="GetScalarTag"/> == <see cref="ScalarTag.Null"/>,
    /// but this method distinguishes them by checking whether source bytes are present.
    /// </summary>
    public bool IsExplicitNull();

    /// <summary>Gets the start position of the current event.</summary>
    public TextPosition CurrentStart { get; }

    /// <summary>Gets the end position of the current event.</summary>
    public TextPosition CurrentEnd { get; }

    /// <summary>
    /// Converts a UTF-8 byte offset in the underlying source to a 1-based line/column <see cref="TextPosition"/>.
    /// Prefer this over <see cref="CurrentStart"/> when the reliable offset is already known (e.g. from
    /// <see cref="GetScalarSlice"/>), because some YAML adapters advance their internal mark past the
    /// current token before the parser can inspect it.
    /// </summary>
    public TextPosition ComputePositionFromOffset(int offset);

    /// <summary>
    /// Gets how many anchors and aliases the reader has read from the source before the current event. An anchor on the
    /// document root is not counted, because an alias of the root is recursive and is not resolved. The parser compares
    /// two counts to find whether a node holds an anchor or an alias.
    /// </summary>
    public int AnchorAndAliasCountBeforeCurrent { get; }

    /// <summary>
    /// Gets whether the current event is read through an alias, or is part of an anchored mapping or sequence other than
    /// the document root. The parser reads it only at the start of a node. An anchor on a scalar is found by
    /// <see cref="AnchorAndAliasCountBeforeCurrent"/> instead.
    /// </summary>
    public bool IsInAnchoredNode { get; }

    /// <summary>
    /// Gets the start position of the current event in the source. For a scalar read through an alias, this is the position
    /// of the alias, not the position in the anchored node that <see cref="CurrentStart"/> gives. For an event in a mapping
    /// or sequence read through an alias, which has no text of its own in the source, this is <c>default</c>.
    /// </summary>
    public TextPosition CurrentSourceStart { get; }
}
