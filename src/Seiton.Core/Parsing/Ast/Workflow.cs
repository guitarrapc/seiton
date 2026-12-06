namespace Seiton.Core.Parsing.Ast;

/// <summary>AST node representing a GitHub Actions workflow file.</summary>
public sealed class Workflow
{
    public StringNodeId Name { get; init; }

    public StringNodeId RunName { get; init; }

    public NodeRange On { get; internal set; }

    public PermissionsId Permissions { get; internal set; }

    public EnvId Env { get; internal set; }

    public DefaultsId Defaults { get; internal set; }

    public ConcurrencyId Concurrency { get; internal set; }

    /// <summary>The workflow-level <c>cache-mode:</c> scalar (presence and location). default = key absent or not a scalar.</summary>
    public StringNodeId CacheMode { get; init; }

    /// <summary>What the workflow-level <c>cache-mode:</c> value means. Read this, not the source bytes of <see cref="CacheMode"/>.</summary>
    public CacheModeKind CacheModeKind { get; init; }

    /// <summary>The <c>jobs:</c> map — range over <see cref="JobEntryData"/> rows. default = key absent.</summary>
    public NodeRange Jobs { get; internal set; }

    public TextRange Range { get; init; }
}

/// <summary>
/// The meaning of a <c>cache-mode:</c> value, classified from the decoded YAML scalar. A double-quoted
/// scalar can spell a value with escapes (<c>"\x77rite"</c>), so the source bytes are not the value.
/// </summary>
public enum CacheModeKind : byte
{
    /// <summary>The key is absent.</summary>
    Unspecified,
    Read,
    Write,
    WriteOnly,
    None,

    /// <summary>The key has a non-scalar value or a scalar outside the four allowed values.</summary>
    Invalid,
}
