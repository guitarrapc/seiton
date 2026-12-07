# Seiton Parser C# Implementation Specification

> C# implementation specification for the parser contract defined in `Seiton_Parser_spec.md`. This document captures C# runtime structures and targeting C# with zero-allocation / high-performance design. See `Seiton_Parser_go_spec.md` for the Go target. Both language specs share the same outline; only language-specific content differs. Linter behavior is specified in `Seiton_Linter_spec.md` and `Seiton_Linter_csharp_spec.md`.

> **Cross-document synchronization rule**: `Seiton_Parser_spec.md` is the source of truth. When this C# spec is updated, also review and update `Seiton_Parser_spec.md` and `Seiton_Parser_go_spec.md` in the same PR/commit scope.

---

## 0. C# Preamble

### 0.1 Contract

#### 0.1.1 Current Contract vs Reference Parity Gap

This document uses the following terms consistently:

- **Current contract**: behavior that Seiton currently implements and treats as part of its supported C# parser/lint surface. This is the behavior that should be covered by regression tests and kept consistent with `Seiton_Parser_spec.md`.
- **Reference parity gap**: behavior present in the reference implementation (`actionlint`) but not fully matched by Seiton yet. A parity gap is not automatically part of Seiton's current contract.
- **Out of scope**: behavior intentionally excluded from this spec's completion criteria. Use this only for explicit non-goals, not as a synonym for "not yet parity-complete".

The source of truth for Seiton's supported behavior is `Seiton_Parser_spec.md`. The actionlint comparison in this section is informational and is used only to highlight parity gaps, not to silently expand Seiton's contract.

#### 0.1.2 actionlint Feature Parity Status

All parser and expression features from actionlint have been implemented in the C# codebase. Linter-side features (Visitor/Pass, Rule Engine) are defined in `Seiton_Linter_csharp_spec.md`.

<details>
<summary>Full parity table (all categories implemented)</summary>

| Category | Summary |
|---|---|
| **AST Construction** | `ParseResult.Workflow` returns a typed `WorkflowRef` facade over the arena-stored AST |
| **AST Range Coverage** | Scalar nodes keep scalar ranges; structural nodes build composite `TextRange` spans |
| **Event Detail Parse** | All five structured event types (`schedule`, `workflow_dispatch`, `workflow_call`, `repository_dispatch`, `image_version`) |
| **workflow_dispatch inputs** | `type`, `options`, `required`, `default` parsed individually |
| **workflow_call inputs/secrets/outputs** | Required validation for `type`/`required`/`value` |
| **schedule cron/timezone** | Parsed individually in mapping |
| **Permissions Structure** | scalar or mapping form |
| **Defaults / Concurrency** | Required-key enforcement in both top-level and job-level forms |
| **Environment** | scalar or mapping form (`name`, `url`, `deployment`) |
| **Runner (runs-on)** | scalar/sequence/mapping + expression into `Runner` |
| **Step ExecRun / ExecAction** | `run`→`ExecRun`, `uses`→`ExecAction`, Docker `entrypoint`/`args` |
| **Matrix & Strategy** | Recursive `RawYAMLValue` parse, `fail-fast`/`max-parallel` typed |
| **Container / Services** | Expression-or-mapping polymorphism for `services`, `credentials`, container/service `env` |
| **YAML Alias Resolution** | Adapter-owned + fatal diagnostic normalization |
| **Duplicate Key Detection** | Case-insensitive via `TryRegisterMappingKey` |
| **Expression Type System** | Full `ExprType` hierarchy, dynamic context, `DynamicContextTypeBuilder`, template/env/index type checks |
| **Expression AST Nodes** | `Identifier`, `MemberAccess`, `WildcardAccess`, `IndexAccess`, `FunctionCall`, `Unary`, `Binary` |
| **Generated Data** | `WebhookTypes.g.cs`, `Availability.g.cs`, `PopularActions.g.cs`, `ContextTypes.g.cs`, `FunctionSpecs.g.cs` |

</details>

#### 0.1.3 Perspectives to Supplement from ghalint

| Perspective | Details |
|---|---|
| Polymorphic YAML fields | Custom parsing patterns for `permissions` (scalar or mapping), `container` (scalar or mapping), `secrets` (`"inherit"` or mapping) — implemented in current C# parser |
| Minimal policy model | ghalint defines structs only for needed fields. This spec builds a full AST but maintains all Job/Step fields to support future rules |

#### 0.1.4 Perspectives to Supplement from zizmor

| Perspective | Details |
|---|---|
| `${{ }}` fenced extraction | Already implemented in C# (`ExpressionExtractor`) |
| JSON Schema auxiliary validation | Explicit non-goal for this parser spec. This is out of scope rather than a parity gap |
| Context risk table (`context-capabilities`) | Managed as generated data. Belongs to the rule layer, not the parser |

### 0.2 Overview

The Seiton Parser C# implementation provides:

1. YAML event-stream parsing via adapter-backed reader (`IYamlStreamReader`)
2. Alias resolution responsibility delegated to YAML adapter/library boundary
3. Hand-written recursive descent parser that builds typed AST
4. Expression parser for `${{ }}` grammar
5. Expression-language intrinsic validation (function existence, arity, operator-local type checks)
6. Expression semantic analyzer with operator-local type validation and type inference utilities (context-dependent checks are linter-owned)
7. Generated metadata usage (webhooks, availability, popular actions)
8. Input document-kind classification (workflow vs action metadata) using path-hint candidate + structure-confirm finalization

> **Boundary note**: Under the refined expression validation boundary (`Seiton_spec.md` §3), the parser owns expression-language intrinsic validation. GitHub Actions context-dependent validation (context availability, function availability by position, dynamic properties, site-aware types) is owned by the linter. The C# implementation reflects this boundary: the parser produces only intrinsic diagnostics, while the linter performs all context-dependent checks via `ExprUndefinedVarRule` and `ExpressionSemanticModel`.

Linter-side runtime details are specified in `Seiton_Linter_csharp_spec.md`.

### 0.3 Structure

Representative source layout for parser-side responsibilities:

| File/Area | Responsibility |
|---|---|
| `src/Seiton.Core/Parsing/WorkflowParser.cs` | Parser entrypoint and recursive-descent implementation |
| `src/Seiton.Core/Parsing/Ast/*` | AST type definitions |
| `src/Seiton.Core/Parsing/ExpressionParser.cs` | Expression recursive descent parser |
| `src/Seiton.Core/Parsing/ExpressionSemanticAnalyzer.cs` | Expression semantic checking/inference |
| `src/Seiton.Core/Parsing/IYamlStreamReader.cs` | YAML adapter boundary contract |
| `src/Seiton.Core/Parsing/VYamlStreamAdapter.cs` | VYaml-backed reader adapter |
| `src/Seiton.Core/Generated/*.g.cs` | Generated parser metadata tables |

### 0.4 YAML/Alias

#### 0.4.1 YAML Adapter Layer (Anti-Corruption Layer)

An **Anti-Corruption Layer** is placed between the parser core and the YAML library.
This layer ensures that replacing the YAML serializer/deserializer does not propagate changes to the parser core.

#### 0.4.2 Architecture

```
┌───────────────────────────────────────────────────────────┐
│  WorkflowParser / parse functions                         │
│  (YAML library independent)                               │
└────────────────────┬──────────────────────────────────────┘
                     │ depends on
                     ▼
┌───────────────────────────────────────────────────────────┐
│  IYamlStreamReader (interface)                            │
│  Minimal YAML reading contract for the parser             │
└────────────────────┬──────────────────────────────────────┘
                     │ implemented by
          ┌──────────┼──────────┐
          ▼          ▼          ▼
   VYamlStream   (future)    FakeYaml
   Adapter       YamlDotNet  StreamReader
                 Adapter     (for testing)
```

#### 0.4.3 IYamlStreamReader Interface

The **sole YAML reading contract** that the parser core depends on.

```csharp
/// <summary>
/// YAML event stream reading abstraction.
/// The parser core depends only on this interface,
/// never referencing concrete YAML libraries directly.
/// </summary>
public interface IYamlStreamReader
{
    // --- State inspection ---
    YamlEventKind CurrentKind { get; }
    bool End { get; }

    // --- Advancement ---
    bool Read();
    void SkipCurrentNode();

    // --- Scalar value retrieval ---
    ReadOnlySpan<byte> GetScalarUtf8();  // valid only until the reader moves
    Utf8Slice GetScalarSlice();
    string? GetScalarString();       // for diagnostics / fallback only
    ScalarTag GetScalarTag();        // !!str, !!bool, !!int, !!float, !!null
    bool IsScalarQuoted();           // single/double quoted
    bool IsExplicitNull();           // true for `null`/`~` literal, false for implicit empty (`key:`)

    // --- Position information ---
    TextPosition CurrentStart { get; }   // line, column, byte offset
    TextPosition CurrentEnd { get; }
}
```

#### 0.4.4 Custom Enumerations

The YAML event types and tag types referenced by the parser core are custom enums independent of any YAML library.

```csharp
/// YAML event type (YAML library independent)
public enum YamlEventKind
{
    None,
    StreamStart,
    StreamEnd,
    DocumentStart,
    DocumentEnd,
    MappingStart,
    MappingEnd,
    SequenceStart,
    SequenceEnd,
    Scalar,
    Alias,
}

/// Scalar tag type (YAML library independent)
public enum ScalarTag
{
    Unknown,
    Str,        // !!str
    Bool,       // !!bool
    Int,        // !!int
    Float,      // !!float
    Null,       // !!null
}

/// Source position
public readonly record struct TextPosition(
    int Offset,
    int Line,
    int Column);
```

#### 0.4.5 VYamlStreamAdapter (VYaml Implementation)

The current default implementation. Holds a VYaml `YamlParser` internally and converts it to `IYamlStreamReader`.

```csharp
internal ref struct VYamlStreamAdapter : IYamlStreamReader
{
    private YamlParser _parser;  // VYaml-specific type

    // --- IYamlStreamReader implementation ---
    // The members read _parser and convert the VYaml API to the custom enum and structs.
    // They also replay aliases and locate scalars in the source (below).

    // VYaml ParseEventType → YamlEventKind conversion
    private static YamlEventKind MapEventKind(ParseEventType vt) => vt switch
    {
        ParseEventType.MappingStart  => YamlEventKind.MappingStart,
        ParseEventType.MappingEnd    => YamlEventKind.MappingEnd,
        ParseEventType.SequenceStart => YamlEventKind.SequenceStart,
        ParseEventType.SequenceEnd   => YamlEventKind.SequenceEnd,
        ParseEventType.Scalar        => YamlEventKind.Scalar,
        // ...
    };
}
```

**Important**: VYaml-specific types (`ParseEventType`, `Marker`, `YamlParser`, etc.) appear only in this file. The parser core and tests never reference them.

**Scalar location**: VYaml reports a scalar's decoded bytes and a mark that is already past the scalar (parser spec §2.6). `ScalarSourceText.TryFindNext` reads the source from the search position, which is the end of the last scalar that was found. It skips white space, comments, indicators, tags, anchors, aliases, directives, document markers, null words, and empty quoted scalars. The token behind them is the scalar when it decodes to the bytes from VYaml:

| Token | How it is compared |
|---|---|
| Quoted scalar | `QuotedScalarText.TryMatch` |
| Block scalar | Line by line, without the indentation. The indentation is the number of spaces before the first text in the source, less the number before it in the value. An indentation in the header is relative to the parent node, which is not known here. When the lines do not match, the header is tried as a plain scalar, because VYaml reads `|` and `>` in a flow collection as the start of one |
| Plain scalar | Line by line. White space at a line break is dropped, one line break is a space, and of several line breaks one or more are kept. A value with a `#` after a blank or a line break is not plain, because such a `#` starts a comment. VYaml can also start a plain scalar at a tab, where a key can start in block context: at the start of a line, or behind the indicators `-`, `?` and `:` that start the line. The value keeps the tab, or starts with the folded line break when only blanks follow the tab. The search tries a tab there, and takes other tabs as white space. In a flow collection VYaml takes every tab as white space, and the search cannot tell that it is in one (parser spec §2.6, "Still open"). VYaml reads the blanks and line breaks behind a plain or block scalar as a part of it, and no token starts in them, so the search for the next scalar starts behind them. Where the search tries a tab, VYaml starts a plain scalar at it or at no later tab of the same white space, so after a failed try the search goes on behind that white space. A match that ends with a colon directly in front of a flow indicator is not taken: in a flow collection VYaml reads that colon as a value indicator, and outside one it reads the flow indicator into the plain scalar |

**Blanks that VYaml writes as NUL bytes**: VYaml 1.6.1 can hold a run of blanks of a scalar in a buffer before it writes the run to the value. The buffer starts at 16 bytes for a plain scalar and 32 for a quoted scalar, and it is kept for the whole scalar. When a run does not fit, VYaml replaces the buffer with an array of twice the size and does not copy the blanks that are in it. The value then has NUL bytes for those blanks, and at least one blank of the run follows them. So a run of 16 or more NUL bytes of the value also matches as many blanks of the text, when the run of blanks there is longer and it is not at the end of a line. A shorter run of NUL bytes is in the text or written by an escape. Such a run of 16 or more is also taken as blanks where the text has a longer run of blanks. A run of blanks has one run of NUL bytes, so the match does not look for a second one in it. Without that limit, the match would read one run of blanks again for each run of NUL bytes in the value. When a scalar that is found has a NUL byte, the adapter copies its value, writes the blanks of the text over the NUL bytes that stand for them, and `GetScalarUtf8` and `GetScalarString` return the copy. The `keysOnly` reader does not locate scalars, so its values keep the NUL bytes.

When the token does not decode to the value, the bytes of the value are searched between the search position and the tokenizer mark, which is never before the end of the scalar. When they are not there, the slice is a guess at the mark. In 1,819 real files (140,734 scalars) and in random YAML (39 million scalars), no scalar with a value needed either (2026-12-01).

Rules that keep this consistent:

- **One answer for one event**: the slice, the quoting, and the start of the current scalar are found once and kept until the reader moves. The parser asks for them in any order. A second read would start behind the scalar.
- **Every scalar moves the search position**: when the reader leaves a scalar whose slice was not read, it finds the scalar first. `SkipCurrentNode` does the same for each scalar that it skips. Two kinds of scalar are left unread: a known key, which the parser matches by its decoded bytes, and a skipped node. Without this step the next scalar is searched from before them.
- **A null word and a null with an empty value move the search position, and an empty quoted scalar does not**: VYaml gives the word of a null, so the reader finds the word like any other scalar when it leaves the null. A block scalar without lines is a null with an empty value, and so is a plain scalar that VYaml starts at a tab and ends before any text (`- \t`). For such a null, the search position moves to the start of the line of the tokenizer mark. The mark is behind the next token, and its line is behind the header or the tab. Otherwise the next scalar is first tried at that text, and that text with the text after it can spell its value (`- ~` followed by `- "~ -"`, `- >` followed by `- "> -"`). An empty key at a tab is different (`\t: x`, `- \t: x`): the mark is behind its colon on the line of the tab, and a search from the start of that line would try the tab again. So when white space follows the colon, and only blanks and indicators are in front of it on its line, the search position moves to the mark. An indicator has a blank behind it, so a key `-` in `-: x` is text. A key `:` in `:: x` has no white space behind it, and the mark is behind that key when the null ends a deeper collection. An empty quoted scalar has no text in the events, so the search skips its spelling. It does not move the search position to the line of the mark, because many of them can be on one long line, and each move would read the line back to the search position.

**Line and column**: the parser asks for a position of every scalar, often more than once, and VYaml has no line for an offset. `TextPositionCursor` keeps the last offset and its line, and continues the count from there. Most offsets are in document order. An alias goes back, because its scalars are at the anchor. The count then goes back from the kept line or starts again at the start of the document, whichever is nearer. Only `\n` ends a line, the column counts bytes, and an offset behind the end of the source has the line and column of the end.

Measured variants that are not used (fastest of 2 process runs, 2026-12-01):

| Variant | Document | Variant | Used |
|---|---|---|---|
| Starts again at the start each time it goes back | 226 KB, an anchor and two aliases in each of 1,200 jobs | 12.3 ms | 10.1 ms |
| Never starts again at the start | 86 KB, one anchor at the top and 1,500 aliases | 4.0 ms | 3.6 ms |
| Counts byte by byte | 86 KB, one anchor at the top and 1,500 aliases | 17.7 ms | 3.6 ms |

On a 9 KB workflow without anchors, every variant took 176 to 186 us.

**Lesson learned**: the cost of a search step must be measured on a long document, not only on a normal workflow. Parse time with 16,000 values (best of 3 runs, 2026-12-01), before and after the search was replaced:

| Document | Before | After |
|---|---|---|
| `env` values on two lines, all different | 8,667 ms | 1,448 ms |
| `env` values on two lines, all equal | the sizes 4,000 to 16,000 were not done after 40 s | 1,125 ms |
| `env` values on one line | 1,057 ms | 1,035 ms |
| One name of 16,000 lines | 2.1 ms | 1.4 ms |

The time that was left grew with the square of the number of scalars, because each position counted the lines from the start of the document. The same documents, and others, before and after `TextPositionCursor` (best of 3 runs or more, 2026-12-01):

| Document | Before | After |
|---|---|---|
| `env` values on two lines, 16,000 keys | 1,455 ms | 177 ms |
| `env` values on one line, 16,000 keys | 1,060 ms | 176 ms |
| Flow sequence of 16,000 values on one line | 176 ms | 22 ms |
| Block sequence of 16,000 `null` | 325 ms | 9 ms |
| Workflow of 9 KB | 0.72 ms | 0.18 ms |
| Workflow of 58 KB | 24.0 ms | 1.1 ms |
| Workflow of 469 KB | 1,524 ms | 9.1 ms |
| Workflow of 6 KB with 120 job secrets | 0.44 ms | 0.11 ms |

| Benchmark (mean of a short run) | Small | Medium | Large |
|---|---|---|---|
| `WorkflowParser.Parse` | 37.5 to 27.7 us | 947 to 214 us | 15.8 to 0.96 ms |
| `LintEngine.Check` | 52.8 to 42.2 us | 1,057 to 339 us | 16.4 to 1.55 ms |
| `LintEngine.Check` with fixes | 58.2 to 55.3 us | 1,591 to 799 us | 25.7 to 10.7 ms |

`Allocated` of the benchmarks is unchanged. A sequence now grows with its length. A mapping still grew with the square of the number of its keys, because the duplicate check compared a key with all keys before it.

A null word did not move the search position at that time, so the scalar behind it was first tried at its place. Each try searched for the end of the line before it failed, so one flow line of 256,000 items in total, null words and other words in turn, took 1.3 to 2.5 s to parse (best of 3 runs). With a check of the bytes after the matched text, it took about 50 ms, also with white space after the null word and a later word that starts with it (2026-12-03). The reader now moves behind each null word, so no try starts at one. The check was removed for that reason and then put back, because a try also fails at a colon in front of a flow indicator. Without the check, a line of 80,000 entries `"k" :[v],` took 454 ms to read, and a line of 160,000 took 1.8 s. With the check, they took 52 and 43 ms (best of 3 runs, 2026-12-03).

When the reader first moved behind null words, it searched only the next token for the word. Behind a scalar that was not found, that token was the scalar, so the search position did not move, and each later null word read the same text again. One line of 80,000 blanks, such a scalar and 40,000 null words took 3.8 s to read. The word is now also searched by its bytes, like the value of any other scalar, and the line takes 26 ms (best of 3 runs, 2026-12-03).

**Duplicate keys**: `DynamicKeySet` holds the keys of one mapping. Up to 64 keys are offsets in the caller's stack buffer, and each new key is compared with all of them. A larger mapping also gets a hash table. The hash is of the key with its ASCII letters in lower case, so keys that differ only in letter case have the same hash. Other bytes keep bit 5, as in the comparison: with bit 5 set in every byte, 16,384 keys that differ only in `@` and `` ` `` had one hash and took 855 ms to parse, and take 18 ms now (2026-12-03). Only `EqualsAsciiIgnoreCase` decides.

Keys are compared by their YAML values. A key is an offset in the source when its source text is its value. A key with escapes or line breaks is copied into an array of the set, because its source text can be another value: `"n\x61me"` is `name`, and a plain `n\x61me` after it is not its duplicate. Until 2026-12-03 the value of the new key was compared with the source text of the keys before it, so `NAME` after `"n\x61me"` was not reported, and a plain `n\x61me` after it was.

Parse time before and after the table (best of 3 runs or more, 2026-12-01):

| Document | Before | After |
|---|---|---|
| `env` values on one line, 16,000 keys | 177 ms | 42 ms |
| `env` values on two lines, 16,000 keys | 177 ms | 49 ms |
| 8,000 jobs | 61 ms | 16 ms |
| 2,000 jobs, 64 `env` keys in each | 80 ms | 76 ms |
| 2,000 jobs, 130 `env` keys in each | 177 ms | 136 ms |

The table costs an allocation for a mapping with more than 64 keys: 2,296 B instead of 1,248 B for 65 keys. None of 1,818 real files has such a mapping. A mapping with a copied key also allocates the array for the copies, of 256 bytes or more.

The diagnostic of a duplicate shows the line and column of the first key. `DynamicKeySet` has a `TextPositionCursor` of its own for them. It starts at the first duplicate, because the first key is in the same mapping, and the start of the document can be far away. The cursor of the reader is not used: it would go back to the first key and forward again for each duplicate. Parse time when each position was counted from the start of the document, and with the cursor (PGO off, fastest of 4 process runs or more, 2026-12-01 and 2026-12-02):

| Document | Before | After |
|---|---|---|
| 16,000 `env` keys, then all of them again | 573 ms | 17 ms |
| The same, the second time in reverse order | 578 ms | 18 ms |
| The same, the second time in random order | 575 ms | 24 ms |
| The same on one line, the second time in random order | 517 ms | 25 ms |
| 4,000 jobs, one duplicate in each | 286 ms | 17 ms |
| 2,000 jobs, one duplicate in each, 100 keys after its first key | 1,227 ms | 167 ms |

A document with 16,000 keys and no duplicate took 7.9 ms before and after. `Allocated` is unchanged. A random order still reads a part of the mapping for each duplicate. A table of line starts would avoid that, but it allocates, and C# does not let the reader be passed to `TryRegisterDynamicKey` together with a `DynamicKeySet` that holds stack memory.

The search alone, measured against the commit before it, on one machine with a 10.2 KB workflow, in 8 alternating process runs (2026-12-01): parse, fastest run 553 us before and 528 us after, median 557 us before and 539 us after (-3%). Parse and lint: fastest run 652 us before and 620 us after, median 656 us before and 628 us after (-4%). The runs after the change show two speeds, about 530 us and 585 us for parse. `Allocated` is unchanged: 248 B, 848 B, and 2608 B for `WorkflowParser.Parse`, and the six `CoreLintBenchmark` values.

**Index in the source of an unescaped value**: `GetStringSourceIndex` walks the quoted text from the place where one of its last two calls for the same value stopped: the last one, or the one before it when the index is before the last. The rules map the expressions of a value in order. `template-injection` and the `run-*-context-direct-use` rules map the start and the end of an expression, and then go back to places in it. The stop is the start of the escape, white-space run, or byte that holds the index, so a later index is reached by the same steps as from the quote.

Lint of one 160 KB `run` with an expression and an escape in every 24 bytes (`run-env-context-direct-use`) or 33 bytes (`template-injection`), 2026-12-03: 28 s and 33 s with a walk from the opening quote for each index, 34 ms and 2.7 s with a walk from the last stop only, and 10 ms and 27 ms from the last two stops.

**Unescaped value storage** (parser spec §2.6): `AstArena` holds two pooled `NodeTable`s, one row per kept value (string index, first byte, length) and one byte store. Both stay empty for a document without escaped quoted scalars, so such a document pays one count check per read. Rows are appended in string index order, and a read finds its row by binary search. `WorkflowParser.AddStringValue` is the single place that keeps a value. It compares the slice with the decoded bytes only for a quoted scalar. `QuotedScalarText.TryMatch` is the one walk over quoted source text. The reader uses it to locate a scalar, the arena uses it to accept a value, and `SourceIndexOf` uses it to map an index. The map is computed on demand and is not stored: only a scalar with escapes needs it, and such scalars are few.

Measured against the commit before the storage, on one machine (2026-11-30), with a 10.6 KB workflow that has no escaped scalar:

- `Allocated` is unchanged: 248 B, 848 B, and 2608 B for `WorkflowParser.Parse`, and 3.74 KB to 83.55 KB for the six `LintEngine.Check` cases.
- Best of 25 rounds in each of 16 alternating process runs. Parse: 693 to 740 us before, 693 to 786 us after. Parse and lint: 814 to 878 us before, 814 to 904 us after. The fastest runs are equal. The medians differ by +1% (parse) and +4% (parse and lint). Single pairs of runs differ by -6% to +10%, and the runs before the change moved by 7% among themselves, so the difference is inside the noise of this method.

**VYaml 1.6.1**: the update from 1.4.0 adds a nesting check to each `Read()`. Measured the same way on a 10.6 KB workflow in 16 alternating process runs (2026-11-30): 685 to 701 us with 1.4.0 (one run 752 us), 684 to 710 us with 1.6.1. `Allocated` is unchanged.

#### 0.4.6 Rationale for the Adapter Layer

| Problem | Solved by adapter |
|---|---|
| VYaml event API changes propagate to the entire parser | Changes are contained within `VYamlStreamAdapter` |
| Tests are coupled to VYaml implementation details | `FakeYamlStreamReader` can inject minimal event sequences directly |
| Parser core responsibilities are mixed with YAML library absorption | Responsibilities are cleanly separated |
| Need to replace with another serializer like YamlDotNet | Just implement a new adapter; parser remains unchanged |
| Scalar tag retrieval (`!!str`, `!!int`, etc.) differs per library | Absorbed by normalizing to `ScalarTag` enum |

#### 0.4.7 Replacement Procedure

1. Create a new adapter class implementing `IYamlStreamReader` (e.g., `YamlDotNetStreamAdapter`)
2. Replace the adapter factory in the entry point (`WorkflowParser.Parse()`)
3. Parse functions in the parser core require **no changes at all**
4. Existing tests pass as-is (because the `IYamlStreamReader` contract is the same)

#### 0.4.8 Scalar Tag Information

Tag information equivalent to actionlint (Go)'s `yaml.Node.Tag` (`!!str`, `!!bool`, `!!int`, `!!float`, `!!null`) is returned by the adapter layer's `IYamlStreamReader.GetScalarTag()` as a `ScalarTag` enum.

- VYaml adapter: Converts from VYaml internal tag information
- YamlDotNet adapter: Converts from `NodeEvent.Tag`
- For libraries without tag information: Fallback estimation based on value content (`"true"` / `"false"` / numeric patterns)

The parser core references only the `ScalarTag` enum and has no knowledge of library-specific tag representations.

#### 0.4.9 Relationship with Current VYaml Adapter

The parser has already completed the adapter migration:

1. `IYamlStreamReader` defines the parser-facing contract.
2. `VYamlStreamAdapter` is the production adapter used by `WorkflowParser.Parse(byte[], string)`.
3. Parser internals run through generic core methods (`ParseCore<TReader> where TReader : IYamlStreamReader, allows ref struct`) to keep adapter calls devirtualizable.
4. VYaml-specific event/type absorption is contained in the adapter boundary.

This means the entry point remains stable while alternate adapters can be introduced without rewriting parser core logic.

#### 0.4.10 Alias Resolution Responsibility (Spec §1.1 step 1b, §3.1.1)

Alias resolution is a current-contract feature owned entirely by the adapter layer.

- **Mechanism**: `VYamlStreamAdapter` implements event-buffering alias resolution. When a YAML anchor event (`&name`) is encountered, the associated node's event sequence is recorded in an in-memory store keyed by VYaml's internal anchor ID. When a YAML alias event (`*name`) is encountered, the stored event sequence is replayed to the parser core as if the aliased node appeared inline.
- **Parser core contract**: The parser core receives alias-normalized events. It never sees raw `Alias` events on a success path.
- **Supported anchor targets**: scalar, sequence, mapping, step mapping, job mapping (see Spec §3.1.1).
- **Known VYaml behavior**: `TryGetCurrentAnchor()` keeps the last anchor for events that are not a node in the source: the end of a collection, and the null of an item without a value (`-`). The adapter looks only at scalars and starts of collections, and only the first event with an anchor ID has the anchor. Each anchor has an ID of its own, also when its name is used again.
- **Skipped nodes**: the parser skips a node that it reports, for example the value of an unknown key or of a duplicate. `SkipCurrentNode` reads the events of the node with `Read()`, so that an anchored node around it records them, an anchor in it can be used later, and an alias in it counts as a use of its anchor.
- **Recording**: the events of all anchored nodes are in one list, each one once. An anchor is the index of its first event. An alias in an anchored node is one event with the index of its anchor, and is expanded each time it is replayed, so the list does not grow faster than the source. Replays are a stack of positions in the list. A recursive alias is an `Alias` event with the position of the alias.
- **Classification**: `ParseClassified` first reads the keys of the root to find `jobs` and `runs`, and skips all values. This read is `keysOnly`: it does not resolve anchors and does not locate scalars.
- **Limits** (parser spec §3.1.1): `Read()` counts events, levels, and the text of replayed scalars. It checks the limits for replayed events only. The depth limit is `YamlParser.MaxDepth`.

- **Position of an anchor or alias**: VYaml has no position for an anchor, and its mark can be behind an alias. The adapter searches for `&name`, or `*name` for an alias, from the end of the last scalar or the last anchor or alias, whichever is later, up to the mark of the current event. It skips comments, tags, and the directives before the document.
- **Root anchor**: `SkipHeader` moves to the root without `Read()`, so it records the name and position of a root anchor itself. The root has no event recording, because an alias of the root is in the root. The anchor counts as used, so a workflow gets no unused-anchor warning for it.

Until 2026-12-02 `SkipCurrentNode` read the events without recording them. A duplicate key in an anchored mapping ended the parse with a fatal error at the alias, an alias behind an anchored node with an unknown key was reported as recursive, and an anchor that was only used in a skipped node was reported as unused. Two more events were lost without any skipped node, so a valid document had wrong diagnostics: the first event of an alias in a nested anchor, and a sequence at the start of a nested anchored sequence.

**Lesson learned**: a document with aliases must give the same result as the document with a copy for each alias. Random workflows were written both ways, and the parser diagnostics and values compared (2026-12-02). Before the change, 10,486 of 60,000 valid documents and 47,209 of 60,000 documents with skipped nodes were different. After it, none of 200,000 was. Two known differences are left out of the comparison: positions, and the warning for an unused anchor.

Measured against the commit before (fastest of 4 alternating process runs, 2026-12-02): parse of a 9 KB workflow 162 us before and 151 us after, 58 KB 1,032 us and 975 us, 86 KB with 1,500 aliases 3.29 ms and 3.12 ms, 154 KB of jobs with large unknown keys 6.39 ms and 6.52 ms. The classification read takes less time than before, and the read that records takes more. `Allocated` is unchanged for a document without anchors (360 B, 960 B, and 2,720 B for the benchmark workflows with PGO off). A 94 KB document with an anchor and an alias in each of 1,200 jobs went from 3.63 MB to 3.30 MB, because the classification read no longer records them.

**Lesson learned**: the position of an anchor was the first `&name` after the last scalar, also in a comment, in a longer name, or of an anchor with the same name that was found before. An anchored collection has no scalar, so several anchors can follow one scalar. The names and positions were compared with those of YamlDotNet for 178,765 random action files with 908,852 anchors (2026-12-02), and none was different. YamlDotNet could not read another 21,235 of the random files.

**Lesson learned**: the events of an alias were copied into each open recording. That grew exponentially for aliases of aliases, and each event was in as many lists as anchors were open. The number of nodes alone is not enough as a limit. Worst cases found (2026-12-02, process start included):

| Document | Before | After |
|---|---|---|
| 7 levels of 10 aliases in a matrix (538 B) | Out of memory with a 4 GB heap | Error, 12 MB |
| 50 open anchors around 45,000 nodes without aliases (90 KB) | 252 MB | 8 MB |
| 50 open anchors around 51,494 nodes, mostly from aliases (666 B) | 252 MB | Error, 0.2 MB |
| 28 anchors with 50 levels each around the one before, in a matrix (3.5 KB, about 40,000 nodes) | Stack overflow, the process ends | Error for the depth |
| 1,000 aliases of a 100 KB `run` (123 KB, 4,023 nodes) | 68 s of lint | Error for the text |
| 157 aliases of a 100 KB `run`, just below the limit for text (109 KB) | Not measured | 11 s of lint |

The last document is slow because the time of lint grows faster than the length of a script, also without aliases.

An independent replay that counts like GitHub gave the same limit at the same line for 34,993 random documents, with 2,382 over the limit for depth, 1,292 for nodes, and 2,361 for text. The comparison with copies found no difference in 200,000 random workflows, and the diagnostics of 2,154 real files and 20,000 random documents did not change. Parse time of a 47 KB workflow without anchors is the same (1,522 us before, 1,507 us after, fastest of 10 process runs), and so is `Allocated` (14,264 B). The 94 KB document with 1,200 anchors went from 3.30 MB to 2.63 MB.

- **Adapter alias failures** are normalized into fatal parse diagnostics at the `WorkflowParser.Parse` entrypoint.
- **Parser core** does not directly manipulate anchor/alias graph structures.

### 0.5 Design

#### 0.5.1 Zero-Allocation Policy

1. Accept UTF-8 input as `ReadOnlySpan<byte>`
2. Use `ReadOnlySpan<byte>` comparisons on hot paths for scalar comparison
3. Store `Utf8Slice` (offset + length) in AST, not `Span<T>`
4. AST map keys are `Utf8Slice` values embedded in arena rows (§2.1); `Utf8String` (`ReadOnlyMemory<byte>`-backed) is used for owned keys outside the AST (generated tables, linter caches); never `System.String`
5. Use generated static tables for metadata lookup
6. Do not hold YAML library-specific types outside the adapter layer
7. **`System.String` is banned on the normal success path** — AST node fields, dictionary keys, parse function return types, and intermediate values must use the UTF-8 type vocabulary defined in §0.2.4

#### 0.5.2 When `System.String` is Permitted (Exhaustive)

`System.String` may appear **only** in the following locations:

1. **Diagnostic output** — `Diagnostic.Message`, `Diagnostic.RuleId`, `Diagnostic.Help`
2. **Rule metadata in diagnostics** — rule ID text in diagnostic output
3. **Diagnostic-only adapter method** — `IYamlStreamReader.GetScalarString()`
4. **Compile-time literal parameters** — section name strings passed to error-reporting helpers (e.g., `"jobs"` in `ParseMapping`)

All other locations — AST node fields, dictionary keys, parse function return types, and intermediate values — must use the UTF-8 type vocabulary (§0.2.4).

#### 0.5.3 Things to Avoid

1. DOM construction of the entire YAML
2. Conversion to `Dictionary<string, object>`
3. Post-processing with `string.Split` or regex
4. LINQ during parsing
5. `new T[]`, `List<T>`, `Dictionary<TKey, TValue>` on hot paths
6. `GetScalarString()` on success paths
7. `System.String` in AST fields or dictionary keys (use `Utf8Slice` / `Utf8String`)
8. UTF-16 transcoding on the normal path

#### 0.5.4 UTF-8 Type Vocabulary

The following types form the string representation layer for the C# implementation. The YAML adapter delivers all scalars as UTF-8 bytes (`ReadOnlySpan<byte>`), and the parser preserves this representation throughout the AST.

| Type | Ownership | Lifetime | Use Case |
|---|---|---|---|
| `ReadOnlySpan<byte>` | Non-owning, stack-only | Current parse position only | Transient key matching, value inspection in parse functions |
| `Utf8Slice` | Non-owning (offset + length into input buffer) | Input buffer lifetime | AST scalar values and embedded map keys in arena rows |
| `Utf8String` | Owning (`ReadOnlyMemory<byte>`) | Unbounded | Owned dictionary keys outside the AST (generated tables, linter caches), case-normalized identifiers |

```csharp
/// Owned immutable UTF-8 byte sequence.
/// Used as dictionary key (outside the AST) where the value must outlive the current parse position.
/// Implements IEquatable<Utf8String> and GetHashCode over raw bytes (XXH64 truncated to 32-bit).
/// No UTF-16 transcoding occurs.
public readonly struct Utf8String : IEquatable<Utf8String>
{
    private readonly ReadOnlyMemory<byte> _memory;
    public ReadOnlySpan<byte> Span => _memory.Span;
    public int Length => _memory.Length;

    // Copying construction (for static literals and parse-time keys)
    public Utf8String(ReadOnlySpan<byte> utf8) => _memory = utf8.ToArray();

    // Zero-copy construction (for linter hot paths referencing source YAML)
    internal Utf8String(ReadOnlyMemory<byte> memory) => _memory = memory;

    // Equality and hashing operate directly on UTF-8 bytes
    public bool Equals(Utf8String other) => Span.SequenceEqual(other.Span);
    public override int GetHashCode() => XxHash64.Hash32(_memory.Span);
}
```

**Construction from parse context:**
- From `ReadOnlySpan<byte>`: `new Utf8String(reader.GetScalarUtf8())` — copies the key bytes
- From `Utf8Slice` (copying): `slice.ToUtf8String(sourceBuffer)` — copies the referenced range
- From `Utf8Slice` (zero-copy): `slice.ToUtf8StringZeroCopy(sourceArray)` — wraps `byte[].AsMemory()` without copying; valid only while the source `byte[]` is alive
- Case-normalized: `Utf8String.FromLowerAscii(span)` — copies with ASCII lower-case conversion

**Design rationale:**
- `Utf8Slice` avoids allocation for AST scalar values and map keys (names, expressions, etc.); map lookups compare key slices in place against the caller's span
- `Utf8String` uses `ReadOnlyMemory<byte>` as its backing store. For static/literal keys (generated code, builtins), the copying constructor `Utf8String(ReadOnlySpan<byte>)` allocates a `byte[]`. For linter hot paths where the source YAML `byte[]` is guaranteed to outlive the `Utf8String`, the zero-copy constructor `Utf8String(ReadOnlyMemory<byte>)` wraps a slice of the existing array without allocation
- `System.String` is never constructed on the normal path — the parser operates entirely in UTF-8 byte space

---

## 1. Overall Parser Flow (Spec §1)

### 1.0.1 Input Document Kind Classification (Spec §1.1.2)

C# parser entrypoint classifies input kind before kind-specific parse traversal.

Normative path hints for action-metadata candidate:

- Basename `action.yml` or `action.yaml`
- `.github/actions/<name>/action.yml` or `.github/actions/<name>/action.yaml`

Normative structural hints for finalization:

- Root `jobs` => workflow
- Root `runs` => action-metadata
- Root has both `jobs` and `runs` => `unknown` + ambiguity diagnostic
- Neither `jobs` nor `runs` => fall back to the path-hint candidate kind (e.g., `action.yml` path resolves to action-metadata even without structural confirmation). This enables required-key diagnostics for malformed action metadata files.

Final kind is confirmed from top-level structure; structure has priority over path hint on conflict.

For browser WASM real-time analysis, `ParseClassified` omits `TryReadRootStructuralHints` and uses the Playground-selected path hint (action metadata) or the workflow default. The normal parser traversal remains responsible for diagnostics. This avoids parsing each keystroke twice and prevents VYaml's skip-only traversal from entering a non-progressing AOT state on incomplete block mappings. Explicit fix operations opt into structural hints through the linter's internal fix path; omitting that pass under Native AOT can leave fix diagnostics visible while producing no edits.

### 1.0.2 Action Metadata Parsing (Spec §2.16)

When `ParseClassified` resolves the document kind to action-metadata, the parser enters action-metadata mode and parses:

- `name`, `description`, `inputs`, `outputs`, `runs`, `branding` sections
- Required-key checks: `description` and `runs` must be present at root level. Missing keys produce error diagnostics at position `1:1`.
- Input/output duplicate key detection
- `runs.using` value parsing and `runs.steps` for composite actions

Implemented in `WorkflowParser.ActionMetadata.cs` (partial class).

### 1.1 Entry Point (Spec §1.1)

```csharp
public static ParseResult Parse(byte[] utf8Yaml, string filePath)
```

- Return: `ParseResult { WorkflowRef Workflow, ActionMetadataRef ActionMetadata, DiagnosticList Diagnostics, HasFatalError, GetString(StringNodeId), GetString(Utf8Slice), GetUtf8, GetBool/GetInt/GetFloat, GetRange..., CopyDiagnostics(), IDisposable }`
- Returns parse diagnostics even if YAML parsing itself fails; `Workflow` is a default ref (`HasValue == false`)
- Errors during AST construction are accumulated, not immediately fatal
- Internal-only: `ParseClassified(byte[] utf8Yaml, string filePath, out AstArena? arena)` additionally returns `DocumentKindClassification` (`PathHintKind`, `FinalKind`, `HasHintMismatch`, `IsAmbiguous`) for linter/CLI routing.

### 1.2 Parse Pipeline

```
Parse(byte[], string)
  1. Create IYamlStreamReader via VYamlStreamAdapter
  2. reader.SkipHeader()
    3. WorkflowParser.ParseWorkflow(reader) → Workflow AST + Diagnostic[]
        4. Return ParseResult
```

### 1.3 Linter Integration

Linter integration behavior for C# is specified in `Seiton_Linter_csharp_spec.md`.

This parser document only assumes the integration boundary from `Seiton_Parser_spec.md` §8:

- Parser emits `ParseResult` (AST + parser diagnostics)
- Linter consumes `ParseResult` as structural input

---

## 2. AST Definitions (Spec §2)

> For field semantics and constraints, see `Seiton_Parser_spec.md` §2.
> Only the C# storage and access contract is defined here. Design conventions, invariants, and rationale live in `.github/docs/architecture_spec_ast.md`.

### 2.1 Storage Model (Data-Oriented AST)

Every composite AST node is a row in a typed struct table (`NodeTable<T>`) owned by the internal `AstArena`; the arena is the sole owner of all node data. There is no node object graph — nodes reference each other through typed handles and ranges.

- **Handles**: 1-based `readonly record struct` IDs (`JobId`, `StepId`, `PermissionsId`, ... in `Ast/NodeIds.cs`; same convention as the scalar `StringNodeId`). `default` = absent (the former `null`), observable as `HasValue == false`.
- **Child lists**: `(first, count)` ranges. Lists whose rows can be appended non-contiguously (nested parsing inserts rows into the same table, e.g. `parallel:` child steps) range over shared ID stores: `StringIdRange` (needs, labels, filter values, ...) and `StepIdRange` (all step lists). Lists whose rows are guaranteed contiguous use `NodeRange` directly over the row table.
- **Maps** (`jobs:`, job `outputs:`, `with:` inputs, `env:` vars, permissions scopes, services, action metadata inputs/outputs, ...): the key is a `Utf8Slice` embedded in the row; the map value is a `NodeRange` over those rows, and lookup is a linear scan within the range. Case sensitivity is fixed per map type: permissions scope names and env var names are case-**sensitive**; all other maps are ASCII case-**insensitive**.
- **Polymorphic nodes** are tagged unions: a `Kind` enum plus a 1-based payload index into a kind-specific payload table. Used by step exec (`StepExecKind`), events (`EventKind`), and raw YAML values (`RawYamlKind`). Every discriminator enum places `None = 0` first so a `default` ref can never read as a valid kind.
- **Roots**: `Workflow` and `ActionMetadata` remain classes, but hold only IDs/ranges (no child object references).
- **Lifecycle**: arena reset clears table counters only. There are no per-node `Reset()` methods, no object pools, and no manual buffer registration. In DEBUG builds a generation counter makes resolving any handle/ref (or `ParseResult`/`LintResult` accessor) after arena reset/dispose throw `InvalidOperationException` instead of silently returning another parse's data; the check compiles out in Release builds (zero cost). `HasValue` and ref equality remain safe (non-throwing) on stale refs.

Deliberate trade-off: replacing the former sealed class hierarchies with `Kind` enums weakens `switch` exhaustiveness from compile errors to warnings, in exchange for uniform node lifetime, zero boxing, and pool-free reset (see `.github/docs/architecture_spec_ast.md` §2).

### 2.2 Public Read Surface (Refs)

`AstArena` is internal; rules, tests, and external callers read the AST exclusively through `readonly struct` facades ("Refs", `Ast/Refs/*.cs`) that wrap (arena, handle):

- `ParseResult.Workflow` / `LintResult.Workflow` return `WorkflowRef`; `ParseResult.ActionMetadata` / `LintResult.ActionMetadata` return `ActionMetadataRef`.
- Node ref properties return other refs: `workflow.Jobs` → `JobRefMap`, `job.Steps` → `StepRefList`, `job.Name` → `StringRef`, and so on for list refs (`*RefList`) and map refs (`*RefMap`).
- Absence is a `default` ref: `HasValue == false`, and every accessor is default-safe — chained reads like `job.Strategy.Matrix.Rows` never throw.
- Scalars: `StringRef` exposes `.Value` (UTF-8 span), `.Slice`, `.Range`, `.Quoted`, `.Expression`, `.ValueEquals("..."u8)`, and `.Decode()` (UTF-16 materialization — diagnostics only). `BoolRef` / `IntRef` / `FloatRef` expose `.Value`, `.Range`, `.Expression`.
- Map refs expose `TryGetValue(ReadOnlySpan<byte> key, out TRef value)`, `ContainsKey`, `Count`, and enumeration; key comparison follows the per-map case-sensitivity contract in §2.1.
- Tagged unions are read as `Kind` plus typed payload accessors: `step.Exec.Kind == StepExecKind.Action` then `step.Exec.AsAction()`. A mismatched accessor returns a default ref.
- Ref equality is handle equality (stable within one parse) — `Dictionary<StepRef, T>` keeps the identity semantics of the former `Dictionary<Step, T>`.

Presence semantics: the former `null` (key absent) maps to `HasValue == false`; "key present but empty" maps to `HasValue == true` with `Count == 0` (ranges) or an empty value (scalars).

### 2.3 Scalar Nodes (Spec §2.6)

String/bool/int/float scalars are rows in dedicated arena tables addressed by `StringNodeId` / `BoolNodeId` / `IntNodeId` / `FloatNodeId`. Each row carries the value (`Utf8Slice` for strings — a non-owning reference into the input buffer, never `System.String`), the quoted flag (strings), the optional embedded `${{ }}` expression (a `StringNodeId`), and the source `TextRange`. Consumers read them via `StringRef` / `BoolRef` / `IntRef` / `FloatRef` (§2.2).

AST design principles:

- `TextRange Range` is held on every row; scalar rows use scalar locations and structural mapping rows use composite spans derived from mapping start/end marks
- `default` IDs/ranges represent YAML omission (§2.1)
- Scalar values and embedded map keys use `Utf8Slice`, never `System.String` — see §0.2.1 and §0.2.4 for the complete type vocabulary

### 2.4 Workflow (Spec §2.2)

The root `Workflow` class (`Ast/Workflow.cs`) holds only handles and ranges:

```csharp
public sealed class Workflow
{
    public StringNodeId Name { get; init; }
    public StringNodeId RunName { get; init; }
    public NodeRange On { get; internal set; }            // range over EventData rows (§2.5)
    public PermissionsId Permissions { get; internal set; }
    public EnvId Env { get; internal set; }
    public DefaultsId Defaults { get; internal set; }
    public ConcurrencyId Concurrency { get; internal set; }
    public NodeRange Jobs { get; internal set; }           // range over key-embedded JobEntryData rows (§2.6)
    public TextRange Range { get; init; }
}
```

Consumers use `WorkflowRef` (`.On` → `EventRefList`, `.Jobs` → `JobRefMap`, ...).

### 2.5 Events (Spec §2.3)

Events are a tagged union (`Ast/EventData.cs`). `Workflow.On` is a `NodeRange` over `EventData` rows; each row carries:

- `Kind` — `EventKind` discriminator: `None`, `Webhook`, `Scheduled`, `WorkflowDispatch`, `WorkflowCall`, `RepositoryDispatch`, `ImageVersion`
- `EventName` — `StringNodeId`
- `Range` — `TextRange`
- Payload — 1-based index into the payload table selected by `Kind`

Kind-specific payload rows (`WebhookEventData`, `ScheduledEventData`, `WorkflowDispatchEventData`, `WorkflowCallEventData`, `RepositoryDispatchEventData`, `ImageVersionEventData`) hold the event configuration; auxiliary row tables hold webhook filters, schedule entries, dispatch inputs, and `workflow_call` inputs/secrets/outputs. String lists (`types`, `workflows`, filter values, `names`/`versions`) are `StringIdRange` values; input/secret/output maps are key-embedded rows read via `*RefMap` facades.

`DispatchInputType` (`None`/`String`/`Number`/`Boolean`/`Choice`/`Environment`) and `WorkflowCallInputType` (`Invalid`/`Boolean`/`Number`/`String`) remain typed enums on the input rows.

`EventRef` exposes `Kind` plus typed payload accessors (`AsWebhook()`, `AsScheduled()`, `AsWorkflowDispatch()`, ...).

### 2.6 Job (Spec §2.4)

A job is a `JobData` row (`Ast/JobData.cs`) addressed by `JobId`:

```csharp
public readonly struct JobData
{
    public StringNodeId Id { get; init; }
    public StringNodeId Name { get; init; }
    public StringIdRange Needs { get; init; }
    public RunnerId RunsOn { get; init; }
    public PermissionsId Permissions { get; init; }
    public EnvironmentId Environment { get; init; }
    public ConcurrencyId Concurrency { get; init; }
    public NodeRange Outputs { get; init; }        // key-embedded JobOutputData rows
    public EnvId Env { get; init; }
    public DefaultsId Defaults { get; init; }
    public StringNodeId If { get; init; }
    public StepIdRange Steps { get; init; }
    public FloatNodeId TimeoutMinutes { get; init; }
    public StrategyId Strategy { get; init; }
    public BoolNodeId ContinueOnError { get; init; }
    public ContainerId Container { get; init; }
    public ServicesId Services { get; init; }
    public WorkflowCallId WorkflowCall { get; init; }
    public SnapshotId Snapshot { get; init; }
    public TextRange Range { get; init; }
}
```

(Key-range fields such as `IfKeyRange` / `RunsOnKeyRange` / `StepsKeyRange` are omitted above; see the source for the full row.)

The workflow `jobs:` map is a `NodeRange` over `JobEntryData { Utf8Slice Key, JobId Job }` rows — an entry/row indirection rather than a direct range over the `JobData` table, so map entries and job rows stay independently addressable (see `.github/docs/architecture_spec_ast.md` §6). `Job.Outputs` is a `NodeRange` over `JobOutputData { Utf8Slice Key, StringNodeId Value }` rows. Both maps are case-insensitive.

### 2.7 Step and Exec (Spec §2.5)

A step is a `StepData` row (`Ast/StepData.cs`) addressed by `StepId`. The exec form is a tagged union embedded in the step row:

```csharp
public readonly struct StepData
{
    public StringNodeId Id { get; init; }
    public StringNodeId If { get; init; }
    public StringNodeId Name { get; init; }
    public BoolNodeId Background { get; init; }   // run/uses modifier only
    public StepExecKind ExecKind { get; init; }   // discriminator
    public int ExecPayload { get; init; }         // 1-based index into the kind-specific payload table (0 = none)
    public EnvId Env { get; init; }
    public BoolNodeId ContinueOnError { get; init; }
    public FloatNodeId TimeoutMinutes { get; init; }
    public TextRange Range { get; init; }
}

public enum StepExecKind { None, Run, Action, Wait, WaitAll, Cancel, Parallel }
```

Kind-specific payload rows: `ExecRunData` (run/shell/working-directory), `ExecActionData` (uses, `with:` inputs as a `NodeRange` over key-embedded case-insensitive `ActionInputData` rows, entrypoint, args), `ExecWaitData` (targets `StringIdRange`), `ExecWaitAllData`, `ExecCancelData` (target), `ExecParallelData` (nested steps). `ExecActionRef.IsSelfRepositoryReference` exposes whether the raw `uses` value begins with the `$/` self-repository prefix. Classification is retained on GitHub Enterprise Server inputs even though that platform does not support the runtime syntax; lint rules own that compatibility diagnostic.

Step lists (`Job.Steps`, `ExecParallelData.Steps`, `ActionMetadataRunsData.Steps`) are `StepIdRange` values over the arena's shared `StepId` list store — never direct ranges over the step row table, because nested `parallel:` parsing appends step rows non-contiguously.

Consumers read `step.Exec` as a `StepExecRef` (`Kind` + `AsRun()` / `AsAction()` / `AsWait()` / `AsCancel()` / `AsParallel()`).

### 2.8 Structural Nodes (Spec §2.7–§2.11)

Structural sections are rows addressed by typed IDs (`Ast/SectionData.cs`):

- `PermissionsData` (`PermissionsId`): `All` (`StringNodeId`, `"read-all"` / `"write-all"`) + `Scopes` — `NodeRange` over key-embedded `PermissionScopeData` rows. Scope lookup is case-**sensitive**.
- `EnvData` (`EnvId`): `Expression` (`StringNodeId`, entire `${{ }}` form) + `Vars` — `NodeRange` over key-embedded `EnvVarData` rows. Var lookup is case-**sensitive**.
- `DefaultsData` (`DefaultsId`) / `DefaultsRunData` (`DefaultsRunId`): shell / working-directory scalars.
- `ConcurrencyData` (`ConcurrencyId`): group / cancel-in-progress / queue scalars.
- `EnvironmentData` (`EnvironmentId`): name / url / deployment scalars.
- `RunnerData` (`RunnerId`): `Labels` (`StringIdRange`), `LabelsExpr`, `Group`. Static labels retain their source text for diagnostic locations. A label that becomes empty after trailing line breaks are removed produces a syntax error.
- `WorkflowCallData` (`WorkflowCallId`): `Uses` + `with:` inputs and `secrets:` as key-embedded case-insensitive row maps + `InheritSecrets` flag. `WorkflowCallRef.IsSelfRepositoryReference` exposes whether the call uses the `$/` self-repository form; semantic validation enforces `$/.github/workflows/{filename}` and GitHub Enterprise Server compatibility.
- `SnapshotData` (`SnapshotId`): job `snapshot:` section.
- `cache-mode` has no row type. `Workflow.CacheMode` and `JobData.CacheMode` hold the scalar as a `StringNodeId`, read through `WorkflowRef.CacheMode` / `JobRef.CacheMode`. The `CacheModeKind` enum (one byte) classifies the value on the same rows. A missing key and a non-scalar value both have no string node, but their kinds are `Unspecified` and `Invalid`, respectively. A valid kind follows the decoded text (parser spec §2.6, §2.17).

Implementation note: `Concurrency.Queue` accepts literal values `single` and `max`. When the scalar contains expression markers, the parser preserves the string node and still performs normal parse-time expression validation (including semantic validation of the expression); only the literal `single`/`max` domain check is skipped for expression-bearing strings.

### 2.9 Strategy / Matrix (Spec §2.13)

- `StrategyData` (`StrategyId`): `Matrix` (`MatrixId`), `FailFast` (`BoolNodeId`), `MaxParallel` (`IntNodeId`), `Range`.
- `MatrixData` (`MatrixId`): `Expression` (whole-block `${{ }}`), `Include` / `Exclude` (`NodeRange` over `MatrixCombinationsData` rows), `Rows` (`NodeRange` over key-embedded `MatrixRowData` rows, case-insensitive), `Range`.
- `MatrixRowData`: `Expression` or `Values` — a `NodeRange` referencing raw YAML values (§2.11) — plus the row `Name`.
- `MatrixCombinationsData`: `Expression` or `Entries` — a `NodeRange` over the combination-entry list store, where each entry is a raw-yaml property range (one mapping per combination).

### 2.10 Container / Services / Credentials (Spec §2.14)

- `ContainerData` (`ContainerId`): `Image` (`StringNodeId`), `Credentials` (`CredentialsId`), `Env` (`EnvId`), `Ports` / `Volumes` (`StringIdRange`), `Options`, `Range`.
- `ServicesData` (`ServicesId`): `Expression` or a `NodeRange` over key-embedded `ServiceData` rows (name + `ContainerId`; lookup case-insensitive), plus `Range`.
- `CredentialsData` (`CredentialsId`): `Username` / `Password` / `Expression` scalars, `Range`.

Implementation notes:

- `services:` accepts either a mapping of named services or a single expression scalar.
- `credentials:` accepts either an expression scalar or a mapping with required `username` + `password`.
- Container-level and service-level `env` reuse the same expression-or-mapping `EnvData` shape as top-level / job-level `env`.

### 2.11 RawYAMLValue

Raw YAML values (matrix entries) are a recursive tagged union: `RawYamlData` rows addressed by `RawYamlId`, discriminated by `RawYamlKind` (`None`, `String`, `Array`, `Object`):

- `String` → `Scalar` (`StringNodeId`)
- `Array` → `Items`: a `NodeRange` over the shared `RawYamlId` list store (nested values append rows non-contiguously)
- `Object` → `Properties`: a `NodeRange` over key-embedded `RawYamlPropData` rows (case-insensitive lookup)

Consumers read them via `RawYamlRef` (`Kind` + kind-specific accessors).

---

## 3. Parse Algorithms (Spec §3)

> For the full parse function → C# method mapping table, see Appendix A.

### 3.1 Parser State

Parse functions are static generic methods that thread their state explicitly:

```csharp
private static ... ParseX<TReader>(
    ref TReader reader,                        // YAML event stream (devirtualized adapter)
    AstArena arena,                            // node row tables + scalar stores (§2.1)
    ref PooledBuffer<Diagnostic> diagnostics,  // pooled diagnostic accumulator
    ...)
```

Parse functions append rows to the arena and return typed IDs/ranges (§2.1). Child lists whose rows would be non-contiguous are collected in scratch `PooledBuffer<T>` buffers and bulk-appended to the shared list stores on completion. The parser accumulates diagnostics and never aborts on the first error (multi-error recovery, Spec §5.1).

### 3.2 Mapping Traversal (Spec §3.3)

Mapping traversal is **inlined** at each call site rather than using a callback delegate. This is because `ReadOnlySpan<byte>` (the key representation) cannot be captured in `Action<T>` delegates.

```csharp
// Conceptual pattern — each parse function embeds this loop directly.
// No callback delegate; key matching is performed inline via ReadOnlySpan<byte>.
private void ParseMappingInline(
    ReadOnlySpan<byte> sectionNameUtf8,  // for diagnostics only
    bool allowEmpty)
{
    // 1. Check for null scalar → allowEmpty ? return : error
    // 2. Expect MappingStart
    // 3. Loop: Read key as ReadOnlySpan<byte>
    //    - Detect duplicate keys via TryRegisterDynamicKey (DynamicKeySet, §0.4.5;
    //      unconditionally ASCII case-insensitive — the shared spec's caseSensitive mode
    //      has no case-sensitive user in the C# implementation)
    //    - Detect "<<" merge key → error
    //    - Switch on key bytes:
    //        if (keyUtf8.SequenceEqual("name"u8)) ...
    //        else if (keyUtf8.SequenceEqual("jobs"u8)) ...
    //        else → UnexpectedKey
    // 4. If !allowEmpty && 0 entries → error
}
```

**Key design:** The caller reads `reader.GetScalarUtf8()` to get the key as `ReadOnlySpan<byte>`, performs `SequenceEqual` comparisons against UTF-8 literal constants (`"name"u8`, `"jobs"u8`, etc.), and never materializes `System.String`. The span is valid only until the reader moves, because VYaml uses the buffer of a scalar again. A message that is written behind the value takes the key from the source (`DecodeUtf8(source, keySlice)`).

**Lesson learned**: the messages `outputs.K must be string`, `with.K must be string` (of a job and of a step), and `secrets.K must be string` read the span of the key behind the value, and had a part of the value in the key: `outputs.def` for `outputs: {abc: [defgh]}`. It was right only when the value had no text or when its buffer was another one. In 2,154 real files and 25 changed copies of each, 132 of 330 such messages were wrong (2026-12-02). No other use was found with a reader that overwrites the bytes of a scalar when it moves. `ScalarSpanLifetimeTests` keeps this check, and runs it on each fixture with each value replaced by a sequence.

### 3.3 Workflow Parse (Spec §3.2)

```csharp
private static Workflow ParseWorkflow<TReader>(ref TReader reader, AstArena arena, ...)
```

Top-level mapping traversal:
- `"name"` → `ParseString`
- `"run-name"` → `ParseString`
- `"on"` → `ParseEvents`
- `"permissions"` → `ParsePermissions`
- `"env"` → `ParseEnv`
- `"defaults"` → `ParseDefaults`
- `"concurrency"` → `ParseConcurrency`
- `"cache-mode"` → `ParseCacheMode` (workflow mode only; in action-metadata mode the key stays unexpected)
- `"jobs"` → `ParseJobs`
- Other → `unexpectedKey`

Post-validation: `on` and `jobs` are required.

### 3.4 Events Parse (Spec §3.4)

```csharp
private static NodeRange ParseEvents<TReader>(...)          // range over EventData rows
private static void ParseEventWithNoConfig<TReader>(...)    // appends one EventData row
```

Three forms: scalar → single event, sequence → multiple events, mapping → events with config.

For mapping form, dispatches by event name:
- `"schedule"` → `ParseScheduleEvent`
- `"workflow_dispatch"` → `ParseWorkflowDispatchEvent`
- `"repository_dispatch"` → `ParseRepositoryDispatchEvent`
- `"workflow_call"` → `ParseWorkflowCallEvent`
- other → `ParseWebhookEvent`

### 3.5 Structural Section Parse (Spec §3.5–§3.8)

```csharp
private static PermissionsId ParsePermissions<TReader>(...)   // Spec §3.5
private static EnvId ParseEnv<TReader>(...)                   // Spec §3.6
private static DefaultsId ParseDefaults<TReader>(...)         // Spec §3.7
private static ConcurrencyId ParseConcurrency<TReader>(...)   // Spec §3.8
private static EnvironmentId ParseEnvironment<TReader>(...)   // Spec §3.14
private static NodeRange ParseOutputs<TReader>(...)           // Spec §3.10 — key-embedded JobOutputData rows
```

Implementation note (Spec §3.8 sync): `concurrency.queue` accepts literal `single` / `max` and reports a parser diagnostic for any other plain literal value. Expression-bearing strings are preserved and validated through the normal expression parsing/semantic-validation path; only the plain-literal value-domain restriction is skipped for those values. Literal `queue: max` with literal `cancel-in-progress: true` reports a parser diagnostic at the `queue` value, independently of the missing-`group` diagnostic.

### 3.6 Job Parse (Spec §3.9–§3.10)

```csharp
private static NodeRange ParseJobs<TReader>(...)          // Spec §3.9 — key-embedded JobEntryData rows
private static JobId ParseJob<TReader>(...)               // Spec §3.10
private static RunnerId ParseRunsOn<TReader>(...)         // Spec §3.13
private static FloatNodeId ParseTimeoutMinutes<TReader>(...)  // validates > 0
```

Job parsing includes reusable workflow detection and constraint validation (Spec §3.10.1):
- If `uses` is present → reusable workflow call; certain keys are forbidden
- If `uses` is absent → normal job; `steps` and `runs-on` are required

Implementation note (2026-04-14):
- C# implementation emits these job-structure diagnostics at parse time in `WorkflowParser.ParseJobNode`.
- Lint rules may still report overlapping diagnostics for AST-only visitor scenarios, but parser output is the primary contract.

`ParseJob` is a **single-pass** mapping walk: `Utf8MappingDispatch` + `ExpectedKeys.JobMappingKeyTable` dispatch job keys (alphabetical order from `expected-keys.json` `job` section). Unknown keys always emit unexpected-key diagnostics via `ExpectedKeys.JobKeys`. The former hand-written `IsKnownJobKey` silent-skip fallback was removed (dead code — all 14 keys were already in the dispatch table).

### 3.7 Step Parse (Spec §3.11–§3.12)

```csharp
private static StepIdRange ParseSteps<TReader>(..., string stepPathPrefix, StepParseContext context)   // Spec §3.11
private static StepId ParseStep<TReader>(..., string stepPathPrefix, int stepIndex, StepParseContext context)  // Spec §3.12
```

`ParseStep` is a **single-pass** mapping walk: `Utf8MappingDispatch` + `StepSchema` select the primary form (`run` / `uses` / `wait` / `wait-all` / `cancel` / `parallel`), optional `background` on run/uses, and per-form value parsing. **`StepParseContext`** (`WorkflowJobStep` | `ParallelChild` | `CompositeActionStep`) enforces GitHub runtime constraints (parallel children and composite steps: `run`/`uses` only; no parallel controls and no `timeout-minutes` in composite). **`IsIfKeyAllowed`** rejects `if:` on `parallel` / `wait` / `wait-all` / `cancel` primaries (D21). `parallel` recurses via `ParseSteps(..., ParallelChild)` with nested path prefix (`jobs.'id'.steps[n].parallel[m]`); step lists are collected in a scratch `PooledBuffer<StepId>` and bulk-appended to the shared `StepId` store (§2.7). `ParseSteps` always returns an anchored (present) range when the `steps:` key exists, even on recovery paths. `WorkflowVisitor` recurses into `ExecParallelRef.Steps`.

### 3.8 Strategy / Matrix Parse (Spec §3.15)

```csharp
private static StrategyId ParseStrategy<TReader>(...)
private static MatrixId ParseMatrix<TReader>(...)
private static NodeRange ParseMatrixCombinations<TReader>(...)   // combination-entry rows
private static RawYamlId ParseRawYamlValue<TReader>(...)
```

Recursive raw-yaml parsing collects array items / object properties / combination entries in scratch `PooledBuffer` buffers and bulk-appends them, preserving range contiguity when nested parsing inserts rows into the same table (§2.1).

### 3.9 Container / Services Parse (Spec §3.16–§3.18)

```csharp
private static ContainerId ParseContainer<TReader>(...)     // Spec §3.16
private static ServicesId ParseServices<TReader>(...)       // Spec §3.17
private static CredentialsId ParseCredentials<TReader>(...) // Spec §3.18
```

---

## 4. Scalar Parsing Helpers (Spec §4)

Scalar tag information (`!!str`, `!!bool`, `!!int`, `!!float`, `!!null`) is obtained via `IYamlStreamReader.GetScalarTag()`, which returns a `ScalarTag` enum normalized by the adapter layer.

### 4.1 parseString (Spec §4.1)

```csharp
internal static StringNodeId ParseString<TReader>(..., bool allowEmpty = false)
```

### 4.2 parseBool (Spec §4.2)

```csharp
internal static BoolNodeId ParseBool<TReader>(...)
```

### 4.3 parseInt (Spec §4.3)

```csharp
internal static IntNodeId ParseInt<TReader>(...)
```

### 4.4 parseFloat (Spec §4.4)

```csharp
internal static FloatNodeId ParseFloat<TReader>(...)
```

### 4.5 parseExpression (Spec §4.5)

```csharp
private static StringNodeId ParseExpression<TReader>(..., string expecting)
```

### 4.6 mayParseExpression (Spec §4.6)

```csharp
private static StringNodeId MayParseExpression<TReader>(...)
```

### 4.7 Collection Helpers (Spec §4.7)

```csharp
internal static StringIdRange ParseStringOrStringSequence<TReader>(
    ..., bool allowEmpty = false, bool allowElemEmpty = false)
```

`ParseStringOrStringSequence` returns a present (anchored) range even on recovery paths when the key exists.

---

## 5. Error Recovery (Spec §5)

### 5.1 Error Reporting

```csharp
private void AddError(TextRange location, string message)
private void AddErrorf(TextRange location, string format, params object[] args)
private void UnexpectedKey(Utf8Slice key, string section, string[] expected)
private void MissingExpression(TextRange location, string expecting)
```

### 5.2 Recovery Patterns

The parser never aborts on a single error. Each parse function:
1. Validates the current event kind
2. On mismatch, reports an error and calls `reader.SkipCurrentNode()`
3. The caller continues processing remaining entries

| Situation | Recovery |
|---|---|
| Unknown key | error + `SkipCurrentNode()` |
| Type mismatch | error + `SkipCurrentNode()` |
| Missing required key | aggregate error after mapping traversal |
| Exclusive constraint violation | aggregate error after mapping traversal |
| YAML parse failure | Add a fatal `yaml parse failure` diagnostic and preserve any parser diagnostics already emitted earlier in the same file; AST may be partial or null |
| Duplicate key | error + ignore the later key (first wins) |

#### Fatal Parse Explanatory Hints (C# Implementation)

After a fatal YAML parse, the `ParseCore` and `ParseClassified` catch blocks first require a reliable VYaml position in the exception message (`Line:`, `Col:`, and parseable `Idx:` markers), then call `TryGetPlainScalarColonHint(source, errorOffset)` to detect common authoring mistakes. If a `run:` or `script:` key with a plain scalar value containing `: ` is found near the error position, the diagnostic's `Help` field is populated with an explanatory message.

Implementation: `WorkflowParser.PlainScalarHint.cs` (partial class).

Heuristic conditions (all must be true):
1. Exception message contains reliable VYaml position markers (`Line:`, `Col:`, `Idx:`) and `Idx:` parses successfully
2. Error line or up to 3 lines above contains `run:` or `script:` as a YAML key
3. YAML node properties (`&anchor`, `!tag`) are skipped before determining the scalar kind
4. Horizontal whitespace after the key or node property may be spaces or tabs
5. The value after the key starts as a plain scalar (not `'`, `"`, `|`, `>`, `#`, `[`, `{`, `*`)
6. The plain scalar value itself (excluding inline comments) contains `: ` (colon-space)
7. Empty/comment-only values (for example `run: # note`) do not trigger the hint

Performance: runs only on the error path (no impact on success-path parsing).

---

## 6. Expression Parser (Spec §6)

### 6.1 Lexer (Spec §6.3)

Inline lexing within `ExpressionParser`. Tokenizes the expression string during recursive descent.

**Double-quote rejection:** When the lexer encounters a `"` character, it emits a diagnostic ("only single quotes are available for string delimiter in expressions") and skips to the closing `"` for error recovery. GitHub Actions expressions only support single-quoted string literals.

### 6.2 Parser (Spec §6.2)

```csharp
public static class ExpressionParser
{
    public static ExpressionNode[] Parse(ReadOnlySpan<char> expression, out int[] arguments);
}
```

**Recursive descent precedence layers (lowest to highest):**

| Precedence | Method | Operators |
|---|---|---|
| 1 (lowest) | `ParseOr()` | `\|\|` |
| 2 | `ParseAnd()` | `&&` |
| 3 | `ParseEquality()` + `ParseRelational()` | `==`, `!=`, `<`, `<=`, `>`, `>=` |
| 4 | `ParseUnary()` | `!` (unary) |
| 5 | Loop within `ParsePrimary()` | `.prop`, `.*`, `[idx]`, `(args)` |
| 6 (highest) | `ParsePrimary()` | literals, identifiers, `(expr)` |

**Note**: Arithmetic operators (`+`, `-`, `*`, `/`, `%`) are intentionally not supported to align with the GitHub Actions expression spec.

**Depth** (parser spec §6.6): `TryEnter` counts the parentheses, brackets, calls, and `!` that the parser is in. Past 100, the parser reports the error once, and each caller returns without a node. Errors behind it are not reported, and there is no root, so no rule walks the tree. `ParseRoot` then counts the depth that GitHub counts and the depth of the tree, in one pass over the nodes. A node is added after its operands, so the pass needs no recursion. It runs only for an expression with more than 50 nodes. `ParseOr` and `ParseAnd` build a chain of more than 8 operands with `ParseBalancedChain`.

**Lesson learned**: the deepest tree of an expression that GitHub accepts is about 450, with 50 levels that each have the next level in the balanced part of a chain of 140 operands. On a thread with 1 MB of stack, lint walked a tree of about 590 levels, and overflowed at about 780 (2026-12-02). Before the change the stack overflowed at about 500 parentheses, nested calls, or nested indexes, and at about 930 operands of `||`, `&&`, `==`, `!`, `.a`, or `['a']`.

Measured against the commit before (fastest of 5 alternating process runs, 2026-12-02): parse of a 47 KB workflow 1,517 us before and 1,527 us after, 1,000 `env` values with an expression 953 us and 989 us, 300 `if` conditions 1,150 us and 1,201 us. `Allocated` is unchanged.

### 6.3 Expression AST (Spec §6.4)

| Spec Node | C# Counterpart |
|---|---|
| `VariableNode` | `Identifier` |
| `ObjectDerefNode` | `MemberAccess` |
| `ArrayDerefNode` | `WildcardAccess` |
| `IndexAccessNode` | `IndexAccess` |
| `FuncCallNode` | `FunctionCall` |
| `NotOpNode` | `Unary (Not)` |
| `CompareOpNode` | `Binary (Equal/NotEqual/Less/…)` |
| `LogicalOpNode` | `Binary (And/Or)` |

### 6.4 Expression Visitor (Spec §6.5)

```csharp
public delegate void ExprNodeVisitor(ExpressionNode node, int parentId, bool entering);

public static void VisitExprNode(
    int nodeId,
    ExpressionNode[] nodes,
    int[] arguments,
    ExprNodeVisitor visitor);
```

---

## 7. Expression Semantic Analysis (Spec §7)

### 7.1 Function Signatures (Spec §7.1)

```csharp
// Current implementation: typed overload-based signature check
// Function name is received as ReadOnlySpan<byte> for zero-allocation lookup.
public static bool TryGetFunctionArity(ReadOnlySpan<byte> nameUtf8, out int minArgs, out int maxArgs)
```

Function name lookup uses UTF-8 byte comparison against a static table of known function names (`"contains"u8`, `"startsWith"u8`, etc.). No `System.String` is materialized for function resolution.

The current C# implementation validates built-in functions through typed overload metadata in `ExpressionSemanticAnalyzer`:
- overload resolution is performed by argument count and `ExprType` compatibility
- diagnostics are emitted for unknown functions, arity mismatches, argument type mismatches, and `format()` placeholder/index mismatches
- supported built-ins currently include `contains`, `startsWith`, `endsWith`, `format`, `join`, `toJson`, `fromJson`, `hashFiles`, `success`, `failure`, `cancelled`, and `always`

This list defines the current C# contract. Additional actionlint built-ins that are not listed here should be treated as reference parity gaps until they are added to `Seiton_Parser_spec.md` and implemented here.

#### 7.1.1 Function Context Restrictions

Two categories of built-in functions have position-dependent availability:

1. **Status check functions** (`success`, `failure`, `cancelled`, `always`): Only available in `if` conditions. Controlled by the `allowStatusCheckFunctions` flag passed from parser call sites.
2. **`hashFiles` function**: Only available in step-level keys (`jobs.<job_id>.steps.*`). Controlled by `Availability.IsStepLevel(context)` check in `ValidateFunctionCall`. Using `hashFiles()` in workflow-level env, job.if, strategy, or other non-step contexts emits an error diagnostic.

### 7.2 Context Availability (Spec §7.2)

```csharp
// Current implementation: generated root-context validation at expression positions
public class ExpressionSemanticAnalyzer
{
    // Checks that root identifiers (github, env, steps, etc.)
    // are available for the current expression position / key location
}
```

The current C# implementation uses `Availability.g.cs` together with the parser call site to enforce position-dependent root availability. The `ExpressionValidationContext` enum is **auto-generated** from `availability.json` with one value per workflow key (34 entries), providing per-key context availability:

- Each workflow key (e.g., `run-name`, `jobs.<job_id>.env`, `jobs.<job_id>.steps.run`) maps to a distinct `ExpressionValidationContext` enum value (e.g., `RunName`, `JobEnv`, `StepRun`).
- The generated `Availability.g.cs` contains:
  - Per-key `byte[][]` root arrays with the exact context roots allowed at that position.
  - `IsRootContextAvailable(context, rootName)` — switch dispatching to the per-key array.
  - `IsStepLevel(context)` — returns true for all `Step*` enum values.
  - `GetContextText(context)` — parser-level category text (e.g., "workflow", "job", "strategy", "step", "step if", "job if").
  - `GetLintCategoryText(context)` — lint-level collapsed text (e.g., "workflow", "job", "step").
- The hand-written enum was removed; it is now generated by `AvailabilityCSharpGenerator` from `availability.json`.
- Parser call sites pass the exact per-key enum value (e.g., `ExpressionValidationContext.StepRun` for `steps.run`, `ExpressionValidationContext.JobIf` for `jobs.<job_id>.if`).
- This design means context check changes require only parser-side call site updates — no pipeline changes needed.

This implements the current C# contract for position-based root-context availability with key-level granularity for all 34 workflow keys Seiton models.

### 7.3 Type System (Spec §7.3)

The current C# implementation provides an `ExprType` hierarchy equivalent in shape to actionlint's core expression types:
- `AnyType` / `NullType` / `BoolType` / `NumberType` / `StringType`
- `ObjectType` (properties map) / `ArrayType` (element type)
- `EmptyObjectType` / `EmptyArrayType`

Type inference is performed bottom-up in `ExpressionSemanticAnalyzer.InferType()` while traversing expressions.

Implemented inference currently covers the current C# contract:
- literals, unary `!`, comparison/logical operators
- member/index/wildcard access over inferred object/array types
- built-in function return types
- `fromJson('<literal-json>')` shape inference for object/array/property/index access

Additional inference behavior from the reference implementation should be described as parity work, not as silently implied current scope.

---

## 8. Linter Integration Reference

Linter-side implementation details are intentionally out of scope in this parser document.

- C# linter runtime contract and implementation mapping: `Seiton_Linter_csharp_spec.md`
- Language-agnostic linter contract: `Seiton_Linter_spec.md`

This section remains as a boundary marker so the §0–§11 outline stays consistent across language companion documents.

---

## 9. Generated Data (Spec §9)

The generated-data pipeline specification has been moved to `Seiton_Update_spec.md`.

This section remains as a boundary marker so the §0–§11 outline stays consistent across language companion documents.

### 9.1 C# Generated Files

| Data | File | Description |
|---|---|---|
| Webhook event + activity types | `WebhookTypes.g.cs` | Static table mapping event names to allowed activity types, filter options, and allowed option names for suggestion |
| Context availability | `Availability.g.cs` | Which expression contexts and special functions are available at each workflow position |
| Popular actions metadata | `PopularActions.g.cs` | Well-known GitHub Actions with expected input/output names and types |
| Context type definitions | `ContextTypes.g.cs` | Built-in context type schemas for all 11 context roots (source: `data/sources/context-types/github/context-types.json`) |
| Function signatures | `FunctionSpecs.g.cs` | Built-in function specs with parameter types and overloads (source: `data/sources/function-specs/github/function-specs.json`) |

For pipeline architecture, CLI commands, data paths, update policy, and conflict resolution, see `Seiton_Update_spec.md`.

### 9.2 C#-Specific Notes

#### 9.2.1 Relationship with Current `OnEventSpecs`

`OnEventSpecs` is a hand-implemented event name + activity types table. It is an implementation detail that may later be replaced by `WebhookTypes.g.cs`; this migration does not change Seiton's current support contract by itself.

---

## 10. Diagnostic Model (Spec §10)

### 10.1 Diagnostic Structure (Spec §10.1)

```csharp
public readonly record struct Diagnostic(
    DiagnosticSeverity Severity,
    string Message,
    TextRange Location,
    string? RuleId = null,
    TextRange[]? RelatedLocations = null,
    string? Help = null,
    string? FilePath = null,
    DiagnosticFix? Fix = null,
    IReadOnlyDictionary<string, string>? Metadata = null);

public readonly record struct DiagnosticFix(
    string Description,
    TextEdit[] Edits);

public readonly record struct TextEdit(
    int Offset,
    int Length,
    string NewText);
```

TextRange:

```csharp
public readonly record struct TextRange(
    int Start,
    int Length,
    int StartLine,
    int StartColumn,
    int EndLine,
    int EndColumn);
```

### 10.2 Location Policy (Spec §10.2)

| Situation | Primary location |
|---|---|
| Unknown key | Key position |
| Type mismatch | Value position |
| Missing required key | Section start position |
| Exclusive constraint violation | Position of the causative key |
| Duplicate key | Position of the 2nd key |
| Expression error | Offset within expression mapped to source position |

### 10.3 Parser-Originated Auto-Fix (Spec §3.4.2a)

The parser attaches `DiagnosticFix` on error paths where a deterministic fix is available.

**Implementation:**
- `SuggestionHelper.FindClosest(input, candidates)` — Case-insensitive Levenshtein distance-based suggestion utility in `Parsing/SuggestionHelper.cs`. Used only on error paths (allocations acceptable).
- `SuggestionHelper.FindClosestFromFormattedKeys(input, formattedKeys)` — Parses pre-formatted `ExpectedKeys` const strings (e.g. `"\"a\", \"b\""`) into candidates and delegates to `FindClosest`. Used for sections whose expected keys come from `Generated/ExpectedKeys.g.cs`.
- `EventSpec.GetAllowedOptionNames()` — generated method in `WebhookTypes.g.cs` returning `string[]` of valid option names per event.
- Fix uses `Utf8Slice` (captured before `reader.Read()`) for byte offset and length of the key to replace.

**Message ordering:** When a suggestion is found, `did you mean "{suggestion}"?` always appears **before** `expected one of {list}`.

**Fixable parser diagnostics:**
- Unknown webhook event option with close Levenshtein match → replaces key with suggestion
- Unknown `image_version` option with close match → replaces key with suggestion (candidates: `names`, `versions`)

**Suggestion-only diagnostics (no auto-fix, all sections):**
- Workflow/action-metadata top-level keys, job keys, step keys, container/service/credential keys, defaults/defaults.run keys, concurrency keys, strategy keys, runs-on keys, schedule/repository_dispatch/workflow_call/workflow_dispatch keys, action metadata input/output/branding/runs keys

---

## 11. Design Decisions

### 11.1 String-Free Normal Path

The C# implementation enforces a **`System.String`-free normal path**: no AST node, dictionary key, or parse function intermediate value uses `System.String`. The UTF-8 type vocabulary (§0.2.4) provides three tiers:

- `ReadOnlySpan<byte>` for transient comparisons (key matching in mapping loops)
- `Utf8Slice` for AST scalar values and embedded map keys (non-owning references into the input buffer)
- `Utf8String` for owned dictionary keys outside the AST (generated tables, linter caches)

This constraint is enforced at the language specification level, not as a guideline. Any code change introducing `System.String` on the success path is a spec violation.

`System.String` appears only in diagnostic output, rule metadata, and compile-time literal parameters — see §0.2.2 for the exhaustive list.

### 11.2 Event-Stream vs DOM

The C# implementation uses an event-stream parser (via `IYamlStreamReader`) rather than a DOM tree. This enables zero-allocation parsing where the YAML document is never fully materialized in memory. Trade-off: no random access to nodes (compared to Go's `yaml.Node` tree model).

### 11.3 ref struct Adapter → Generic Type Parameter

`ref struct` cannot implement interfaces in current C#. To maintain both the `ref struct` performance advantage and the adapter abstraction:

- Use `WorkflowParser<TReader> where TReader : IYamlStreamReader` to enable JIT devirtualization
- All parse functions become generic on `TReader`
- The concrete adapter type is known at compile-time, eliminating virtual dispatch overhead

### 11.4 Two-Pass Step Parsing (Spec §3.12)

Same pattern as Go: steps are parsed in two passes because the step kind determines which keys are valid, but the `run`/`uses` key may appear anywhere in the mapping. With event-stream parsing, entries are buffered during Pass 1 since they cannot be re-read.

### 11.5 Polymorphic YAML Fields (Spec §14)

The event-stream equivalent of Go's `switch n.Kind` pattern:

```csharp
// Check current event kind for polymorphic dispatch
switch (reader.CurrentKind)
{
    case YamlEventKind.Scalar:
        // simple form
        break;
    case YamlEventKind.MappingStart:
        // detailed form
        break;
    default:
        AddError(reader.CurrentStart, "...");
        reader.SkipCurrentNode();
        break;
}
```

### 11.6 Case Sensitivity (Spec §13)

Same rules as Go. The `ParseMapping` helper supports case-insensitive mode via `ReadOnlySpan<byte>` comparison with `ToLowerInvariant` equivalence, avoiding string materialization.

---

## Appendix A: Seiton Parser Function → C# Mapping

> The "Spec Function" column lists the canonical function names defined in `Seiton_Parser_spec.md` §1–§4.
> The "C# Conceptual counterpart" column points to the closest corresponding code location in C#. Exact method signatures are listed when they exist verbatim; otherwise the entry names the representative helper or dispatch site that owns the behavior.

### A.1 Entry Point

| Spec Function | C# Conceptual counterpart | Spec § |
|---|---|---|
| `Parse(utf8Yaml, filePath)` | `WorkflowParser.Parse(byte[], string)` | §1.1 |

### A.2 Workflow-Level Parse Functions

| Spec Function | C# Conceptual counterpart | Spec § |
|---|---|---|
| `ParseWorkflow(utf8Yaml)` | `WorkflowParser.ParseCoreInner<TReader>(...)` | §3.2 |
| `ParseEvents(node)` | `WorkflowParser.ParseOnEvents<TReader>(...)` | §3.4 |
| `ParsePermissions(node)` | `WorkflowParser.ParsePermissionsNode<TReader>(...)` | §3.5 |
| `ParseEnv(node)` | `WorkflowParser.ParseEnvNode<TReader>(...)` | §3.6 |
| `ParseDefaults(node)` | `WorkflowParser.ParseDefaultsNode<TReader>(...)` | §3.7 |
| `ParseConcurrency(node)` | `WorkflowParser.ParseConcurrencyNode<TReader>(...)` | §3.8 |
| `ParseJobs(node)` | `WorkflowParser.ParseCoreInner<TReader>(...)` root dispatch + `WorkflowParser.ParseJobNode<TReader>(...)` | §3.9 |

### A.3 Event Parse Functions

| Spec Function | C# Conceptual counterpart | Spec § |
|---|---|---|
| `parseEventWithNoConfig(node)` | `BuildSimpleEvent(...)` and scalar/sequence branches in `WorkflowParser.ParseOnEvents<TReader>(...)` | §3.4.1 |
| `ParseWebhookEvent(name, configNode)` | `WorkflowParser.ParseWebhookEventWithOptions<TReader>(...)` | §3.4.2 |
| `parseWebhookEventFilter(name, node)` | Inline filter branches inside `WorkflowParser.ParseWebhookEventWithOptions<TReader>(...)` | §3.4.2 |
| `ParseScheduleEvent(pos, node)` | `WorkflowParser.ParseScheduleEvent<TReader>(...)` | §3.4 |
| `ParseWorkflowDispatchEvent(pos, node)` | `WorkflowParser.ParseWorkflowDispatchEvent<TReader>(...)` | §3.4 |
| `ParseWorkflowCallEvent(pos, node)` | `WorkflowParser.ParseWorkflowCallEvent<TReader>(...)` | §3.4 |
| `ParseRepositoryDispatchEvent(pos, node)` | `WorkflowParser.ParseRepositoryDispatchEvent<TReader>(...)` | §3.4 |

### A.4 Job / Step Parse Functions

| Spec Function | C# Conceptual counterpart | Spec § |
|---|---|---|
| `ParseJob(id, node)` | `WorkflowParser.ParseJobNode<TReader>(...)` | §3.10 |
| `ParseSteps(node)` | `WorkflowParser.ParseSteps<TReader>(...)` | §3.11 |
| `ParseStep(node)` | `WorkflowParser.ParseStep<TReader>(...)` | §3.12 |
| `parseStepExecAction(entries, isDocker)` | Inline assembly in `WorkflowParser.ParseStep<TReader>(...)` | §3.12.1 |
| `parseStepExecRun(entries)` | Inline assembly in `WorkflowParser.ParseStep<TReader>(...)` | §3.12.2 |

### A.5 Structural Section Parse Functions

| Spec Function | C# Conceptual counterpart | Spec § |
|---|---|---|
| `ParseRunsOn(node)` | `WorkflowParser.ParseRunsOnNode<TReader>(...)` | §3.13 |
| `ParseEnvironment(node)` | `WorkflowParser.ParseEnvironmentNode<TReader>(...)` | §3.14 |
| `ParseOutputs(node)` | `WorkflowParser.ParseOutputsNode<TReader>(...)` | §3.10 |
| `ParseStrategy(node)` | `WorkflowParser.ParseStrategy<TReader>(...)` | §3.15 |
| `ParseMatrix(node)` | `WorkflowParser.ParseMatrix<TReader>(...)` | §3.15 |
| `parseMatrixCombinations(sec, node)` | `WorkflowParser.ParseMatrixCombinations<TReader>(...)` | §3.15 |
| `parseRawYAMLValue(node)` | `WorkflowParser.ParseRawYamlValue<TReader>(...)` | §3.15 |
| `ParseContainer(section, node)` | `WorkflowParser.ParseContainerLike<TReader>(...)` | §3.16 |
| `ParseServices(node)` | `WorkflowParser.ParseServices<TReader>(...)` | §3.17 |
| `ParseCredentials(node)` | `WorkflowParser.ParseCredentials<TReader>(...)` | §3.18 |

### A.6 Generic Mapping / Collection Helpers

| Spec Function | C# Conceptual counterpart | Spec § |
|---|---|---|
| `ParseMapping(sectionName, allowEmpty, caseSensitive)` | Inline mapping traversal pattern + `TryRegisterDynamicKey(...)` (duplicate detection is unconditionally case-insensitive; the spec's case-sensitive mode has no C# user) | §3.3 |
| `parseStringOrStringSequence(sec, node, allowEmpty, allowElemEmpty)` | `WorkflowParser.ParseStringOrStringSequence<TReader>(...)` | §4.7 |

### A.7 Scalar Helpers

| Spec Function | C# Conceptual counterpart | Spec § |
|---|---|---|
| `parseString(node, allowEmpty)` | `WorkflowParser.ParseString<TReader>(...)` | §4.1 |
| `parseBool(node)` | `WorkflowParser.ParseBool<TReader>(...)` | §4.2 |
| `parseInt(node)` | `WorkflowParser.ParseInt<TReader>(...)` | §4.3 |
| `parseFloat(node)` | `WorkflowParser.ParseFloat<TReader>(...)` | §4.4 |
| `parseExpression(node, expecting)` | `WorkflowParser.ParseExpression<TReader>(...)` | §4.5 |
| `mayParseExpression(node)` | `WorkflowParser.MayParseExpression<TReader>(...)` | §4.6 |
| `parseTimeoutMinutes(node)` | Inline `ParseFloat<TReader>(...)` + `> 0` validation in job/step parse sites. The step site also warns for a fraction and above 360 | §3.10, §3.12 |

### A.8 Visitor / Pass

| Spec Function | C# Conceptual counterpart | Spec § |
|---|---|---|
| `Visitor.Visit(workflow)` | `WorkflowVisitor.Visit(WorkflowRef)` | `Seiton_Linter_spec.md` §4.2 |
| `Pass` interface | `IPass` | `Seiton_Linter_spec.md` §4.1 |
| `Rule` interface | `IRule : IPass` | `Seiton_Linter_spec.md` §4.3 |

### A.9 Alias Resolution

| Spec Function | C# Conceptual counterpart | Spec § |
|---|---|---|
| `resolveAliases(root)` | Handled by YAML adapter layer (`VYaml`) | §1.1 step 1b |

## Appendix B: Seiton Expression Parser → C# Mapping

> The "Spec Element" column lists the canonical expression parser components defined in `Seiton_Parser_spec.md` §6–§7.
> The "C# Counterpart" column shows the actual C# type or method name in the `ExpressionParser` nested class.

| Spec Element | C# Counterpart |
|---|---|
| Expression Lexer (§6.3) | Inline lexing within `ExpressionParser` |
| `parseLogicalOr` (§6.2) | `ExpressionParser.ParseOr()` |
| `parseLogicalAnd` (§6.2) | `ExpressionParser.ParseAnd()` |
| `parseComparison` (§6.2) | `ExpressionParser.ParseEquality()` + `ParseRelational()` |
| `parsePrimary` (§6.2) | `ExpressionParser.ParsePrimary()` |
| `parseIdent` (§6.2) | `ExpressionParser.ParseKeywordOrIdentifier()` |
| `parsePostfix` (§6.2) | Loop within `ExpressionParser.ParsePrimary()` |
| `VariableNode` (§6.4) | `Identifier` |
| `ObjectDerefNode` (§6.4) | `MemberAccess` |
| `ArrayDerefNode` (§6.4) | `WildcardAccess` |
| `IndexAccessNode` (§6.4) | `IndexAccess` |
| `FuncCallNode` (§6.4) | `FunctionCall` |
| `NotOpNode` (§6.4) | `Unary (Not)` |
| `CompareOpNode` (§6.4) | `Binary (Equal/NotEqual/Less/…)` |
| `LogicalOpNode` (§6.4) | `Binary (And/Or)` |
| arithmetic ops | — (not supported, aligned with GHA spec) |
| Expression Visitor (§6.5) | `ExprNodeVisitor` delegate + `VisitExprNode()` |
| Expression Semantic Checker (§7) | `ExpressionSemanticAnalyzer` |
| Built-in Function Signatures (§7.1) | `TryGetFunctionArity()` + typed overload metadata |
| Context Availability (§7.2) | Generated availability checks |
| ExprType hierarchy (§7.3) | `ExprType` hierarchy + `InferType()` |
