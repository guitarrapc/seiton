# Seiton Parser Specification

> This document is language-neutral — it specifies WHAT the Parser does, not HOW a specific implementation achieves it. Defines the parser contract for syntactic analysis, AST construction, and expression parsing/validation. For C#-specific implementation details, see `Seiton_Parser_csharp_spec.md`, For Go-specific implementation details, see `Seiton_Parser_go_spec.md`. Parser and linter behavior are specified in `Seiton_Parser_spec.md` and `Seiton_Linter_spec.md`.

> **Cross-document rule**: This spec is the source of truth. When revised, also review and update `Seiton_Parser_csharp_spec.md`, `Seiton_Parser_go_spec.md` for consistency.

---

## 1. Overall Parser Flow

```
  ┌───────────────────────────────────────────────────────────────┐
  │                        Parse()                                │
  │                                                               │
  │  1. Parse(utf8Yaml)                                           │
  │     1a. Read events via YAML Adapter Layer                    │
  │     1b. Resolve aliases                                       │
  │     1c. Parser.parse() -> Workflow AST                        │
  │     1d. Collect syntax diagnostics                            │
  │  2. Parse expression-bearing scalar values                    │
  │  3. Run expression semantic validation                         │
  │  4. Return ParseResult(workflow, diagnostics, fatalFlag)      │
  └───────────────────────────────────────────────────────────────┘
```

### 1.1 Entry Point

```
Parse(utf8Yaml, filePath) -> owned parse result
```

- Return: owned parse result containing `Workflow?`, `Diagnostic[]`, `HasFatalError`
- Returns `Diagnostic[]` even if YAML parsing itself fails; `Workflow` is null in that case
- Errors during AST construction are accumulated, not immediately fatal

### 1.1.2 Input Document Kind Classification

Before parser-kind-specific traversal, Seiton classifies input as one of:

- `workflow`
- `action-metadata`
- `unknown` (classification failure)

Classification contract:

1. Build a candidate kind from `filePath` path hints.
2. Confirm/finalize kind from YAML top-level structure.
3. When hint and structure disagree, structure wins and a diagnostic must report mismatch.

Normative structural hints (finalization stage):

- Workflow candidate is confirmed when root mapping has `jobs`.
- Action-metadata candidate is confirmed when root mapping has `runs`.
- If both `jobs` and `runs` exist, classify as `unknown` and emit ambiguity diagnostic.
- If neither `jobs` nor `runs` is present, fall back to the path-hint candidate kind. This allows action metadata files that lack `runs:` (e.g., malformed `action.yml`) to still be parsed as action metadata when the file path indicates it, enabling proper required-key diagnostics.

Normative path hints (fast candidate stage):

- Basename `action.yml` or `action.yaml` -> `action-metadata` candidate
- Path matching `.github/actions/<name>/action.yml` or `.github/actions/<name>/action.yaml` -> `action-metadata` candidate

Workflow-path hints are optional optimization only. Final kind is always structure-derived.

Browser WASM real-time analysis is the exception: the Playground's explicit document selection is authoritative, so continuous lint/flow parsing omits the structural-hint pre-pass and performs one kind-specific traversal. An action-metadata selection supplies an action-metadata path hint; other selections use workflow mode. This prevents a skip-only YAML traversal from blocking on transient, incomplete editor input. Explicit fix operations may use structural finalization because they operate on a stable editor snapshot and require the full fix-capable parse path.

### 1.1.1 Supported Scope and Reference Parity

This document defines Seiton's formal parser contract.

- Behavior described in this document is **in scope** for Seiton and should be kept consistent with implementation and regression tests.
- Language-specific documents may compare Seiton against reference implementations such as actionlint. Those comparisons are informational and may identify **reference parity gaps**, but they do not expand Seiton's formal contract by themselves.
- A behavior is **out of scope** only when this specification or a companion spec explicitly marks it as a non-goal.
- Features present in a reference implementation but absent from this document are not part of Seiton's supported contract until they are added here.

### 1.2 Reference Implementation Correspondence

| actionlint (Go) | seiton |
|---|---|
| `yaml.Unmarshal` -> `yaml.Node` tree | Reads event stream via YAML adapter |
| `parser.resolveAliases()` | Handled in adapter layer or YAML library internals |
| `parser.parse()` -> `*Workflow` | `Parser.parse()` -> `Workflow` AST node |

### 1.3 Parse Call Sequence (Parse -> Interpret -> Evaluate)

```mermaid
sequenceDiagram
  autonumber
  participant Caller as Parse entrypoint
  participant Adapter as YAML Adapter
  participant Parser as WorkflowParser
  participant AST as Workflow AST
  participant Expr as Expression Parser
  participant Sem as Expression Semantic Analyzer

  Caller->>Adapter: Read UTF-8 YAML event stream
  Caller->>Parser: Parse(utf8Yaml, filePath)
  Parser->>Adapter: Pull events / resolve aliases
  Parser->>Parser: Interpret keys and node kinds
  Parser->>AST: Construct typed nodes + ranges
  loop expression-bearing fields
    Parser->>Expr: ParseExpression(${{ ... }})
    Expr-->>Parser: Expression AST
    Parser->>Sem: Validate context/types/functions
    Sem-->>Parser: semantic diagnostics
  end
  Parser-->>Caller: ParseResult(workflow, diagnostics)
```

---

## 2. AST Definitions

### 2.1 Design Principles

1. All major nodes carry source position (range)
2. Scalar values are stored as UTF-8 byte-sequence offset/length pairs by default; materialized to strings only when needed
3. Nullable fields represent "omitted in YAML"
4. Locations where expressions are allowed have an Expression field
5. Variable-length elements are stored as arrays

### 2.2 Workflow (Root)

| Field | Type | Required | Description |
|---|---|---|---|
| Name | StringNode? | - | `name:` |
| RunName | StringNode? | - | `run-name:` |
| On | Event[] | ✓ | `on:` section |
| Permissions | Permissions? | - | `permissions:` |
| Env | Env? | - | `env:` |
| Defaults | Defaults? | - | `defaults:` |
| Concurrency | Concurrency? | - | `concurrency:` |
| CacheMode | StringNode? | - | `cache-mode:` (§2.17) |
| CacheModeKind | CacheModeKind | - | Decoded meaning of `cache-mode:` (§2.17) |
| Jobs | map[string, Job] | ✓ | `jobs:` mapping |
| Range | TextRange | ✓ | Source range |

### 2.3 Event (`on:` Section)

Event has the following derived types:

- **WebhookEvent**: Webhook events such as `push`, `pull_request`
- **ScheduledEvent**: `schedule` event
- **WorkflowDispatchEvent**: `workflow_dispatch` event
- **WorkflowCallEvent**: `workflow_call` event
- **RepositoryDispatchEvent**: `repository_dispatch` event
- **ImageVersionEvent**: `image_version` event

All Events have `EventName` and `Range`.

#### 2.3.1 WebhookEvent

| Field | Type | Description |
|---|---|---|
| Hook | StringNode | Event name |
| Types | StringNode[]? | Activity types |
| Branches | WebhookEventFilter? | `branches:` filter |
| BranchesIgnore | WebhookEventFilter? | `branches-ignore:` filter |
| Tags | WebhookEventFilter? | `tags:` filter |
| TagsIgnore | WebhookEventFilter? | `tags-ignore:` filter |
| Paths | WebhookEventFilter? | `paths:` filter |
| PathsIgnore | WebhookEventFilter? | `paths-ignore:` filter |
| Workflows | StringNode[]? | `workflows:` for `workflow_run` |

WebhookEventFilter has `Name` (filter name) and `Values` (string array).

#### 2.3.2 ScheduledEvent

| Field | Type | Description |
|---|---|---|
| Schedules | ScheduleEntry[] | List of cron entries |

ScheduleEntry: `Cron` (StringNode?, required), `Timezone` (StringNode?)

#### 2.3.3 WorkflowDispatchEvent

| Field | Type | Description |
|---|---|---|
| Inputs | map[string, DispatchInput]? | Input definitions |

DispatchInput: `Name`, `Description?`, `Required?`, `Default?`, `Type` (None/String/Number/Boolean/Choice/Environment), `Options?`

**Empty option policy**: Empty strings (`''`) in `Options` are intentionally allowed without diagnostic. This is a legitimate GitHub Actions pattern for choice-type inputs representing "no selection" (e.g., `default: ''` with `options: ['', 'enable', 'disable']`). The parser collects empty option elements in the AST but does not emit an error.

#### 2.3.4 WorkflowCallEvent

| Field | Type | Description |
|---|---|---|
| Inputs | WorkflowCallEventInput[]? | Input definitions |
| Secrets | map[string, Secret]? | Secret definitions |
| Outputs | map[string, Output]? | Output definitions |

WorkflowCallEventInput: `Name`, `Id` (lower-case), `Description?`, `Required?`, `Default?`, `Type` (Invalid/Boolean/Number/String, required)

WorkflowCallEventSecret: `Name`, `Description?`, `Required?`

WorkflowCallEventOutput: `Name`, `Description?`, `Value` (required)

#### 2.3.5 RepositoryDispatchEvent

| Field | Type | Description |
|---|---|---|
| Types | StringNode[]? | Custom event types |

#### 2.3.6 ImageVersionEvent

| Field | Type | Description |
|---|---|---|
| Names | StringNode[]? | Image name patterns |
| Versions | StringNode[]? | Image version patterns |

### 2.4 Job

| Field | Type | Required | Description |
|---|---|---|---|
| Id | StringNode | ✓ | Job ID |
| Name | StringNode? | - | `name:` |
| Needs | StringNode[]? | - | `needs:` |
| RunsOn | Runner? | ※ | `runs-on:` (required for normal jobs) |
| Permissions | Permissions? | - | `permissions:` |
| Environment | Environment? | - | `environment:` |
| Concurrency | Concurrency? | - | `concurrency:` |
| Outputs | map[string, Output]? | - | `outputs:` |
| Env | Env? | - | `env:` |
| Defaults | Defaults? | - | `defaults:` |
| If | StringNode? | - | `if:` |
| Steps | Step[]? | ※ | `steps:` (required for normal jobs) |
| TimeoutMinutes | FloatNode? | - | `timeout-minutes:` (> 0) |
| Strategy | Strategy? | - | `strategy:` |
| ContinueOnError | BoolNode? | - | `continue-on-error:` |
| Container | Container? | - | `container:` |
| Services | Services? | - | `services:` |
| CacheMode | StringNode? | - | `cache-mode:` (§2.17) |
| CacheModeKind | CacheModeKind | - | Decoded meaning of `cache-mode:` (§2.17) |
| WorkflowCall | WorkflowCall? | ※ | `uses:` reusable workflow call |

### 2.5 Step

| Field | Type | Required | Description |
|---|---|---|---|
| Id | StringNode? | - | `id:` |
| If | StringNode? | - | `if:` |
| Name | StringNode? | - | `name:` |
| Background | BoolNode? | - | `background:` modifier on `run` / `uses` steps only (bool literal; no expression) |
| Exec | StepExec | ✓ | Execution content (see below) |
| Env | Env? | - | `env:` |
| ContinueOnError | BoolNode? | - | `continue-on-error:` |
| TimeoutMinutes | FloatNode? | - | `timeout-minutes:` (> 0; warning for a fraction or above 360, §3.12) |

**Execution primary (mutually exclusive per step object):** `run` | `uses` | `wait` | `wait-all` | `cancel` | `parallel`. Per-form allowed keys and unexpected-key descriptions are generated from the **`step-schema` dataset** (`StepSchema.g.cs`).

**ExecRun** (`run:`): `Run` (required), `Shell?`, `WorkingDirectory?`

**ExecAction** (`uses:`): `Uses` (required), `Inputs?` (`with:`), `Entrypoint?` (docker only), `Args?` (docker only). A `Uses` value beginning with `$/` is a self-repository reference: on GitHub.com it resolves from the repository root at the exact commit running the workflow and does not require checkout. This form is supported wherever `./` action references are supported, including workflow steps and composite action steps. GitHub Enterprise Server does not support this runtime syntax; the parser still preserves and classifies it so semantic rules can report the platform incompatibility.

**ExecWait** (`wait:`): `Targets` — plain string or non-empty string sequence

**ExecWaitAll** (`wait-all:`): marker only; value must be null, empty, or `true`

**ExecCancel** (`cancel:`): `Target` — non-empty plain string

**ExecParallel** (`parallel:`): `Steps` — non-empty nested step sequence (same parse rules as job `steps:`)

### 2.6 Common Node Types

| Node | Fields | Description |
|---|---|---|
| **StringNode** | Value, Quoted, Range | Positioned string value. Can determine whether it contains `${{` |
| **BoolNode** | Value, Expression?, Range | Boolean literal or expression |
| **IntNode** | Value, Expression?, Range | Integer literal or expression |
| **FloatNode** | Value, Expression?, Range | Floating-point literal or expression |

**A string value is a slice of the source.** `Value` is text from the document, so no copy is made, and an offset inside `Value` is an offset in the document. For most scalars the source text and the decoded YAML value are the same bytes. They differ for a quoted scalar with escapes, for a block scalar, and for a scalar that continues on the next line.

| Scalar | `Value` | Decoded YAML value |
|---|---|---|
| Plain scalar, or quoted scalar without escapes: `echo hi` | `echo hi` | the same |
| Double-quoted scalar with `\` escapes: `"echo \"hi\""` | `echo \"hi\"` (the source text) | `echo "hi"` |
| Single-quoted scalar with a doubled quote: `'it''s'` | `it''s` (the source text) | `it's` |
| Quoted scalar whose source text holds the decoded value: `"feature\\"` | `feature\` (that part of the source text) | `feature\` |
| Block scalar | the lines with their indentation | the lines without it |
| Plain scalar on several lines | the lines with their indentation | the lines joined: one line break is a space |

Parse-time validation (expressions, numbers, closed value sets) reads the decoded value. Lint rules read `Value`, except for expressions and the shell quoting around an expression in `run:` (see "The unescaped value" below). A `uses:` is read as written: `escaped-uses` reports one whose `UnescapedValue` is not its `Value` (linter spec §4.5.5).

**The unescaped value.** A string node of a value also gives its decoded YAML value as `UnescapedValue`. For a quoted scalar with escapes, the AST keeps the decoded bytes beside the source slice. For every other scalar, `UnescapedValue` is `Value`. A block scalar and a plain scalar on several lines are among these: their `Value` already is what rules read, and it keeps that meaning. `SourceIndexOf` maps an index in `UnescapedValue` to the index in `Value` where that byte is written, so a position found in the decoded value is reported where the text is in the document. An index inside one escape maps to the start of the escape.

| Read | Use it for |
|---|---|
| `Value` | Positions, fix edits, and content that is compared as written |
| `UnescapedValue` + `SourceIndexOf` | An expression: the body of `if:`, and every `${{ }}` in a value. The shell quoting around an expression in `run:` |
| `UnescapedValue` | The value shown in the `escaped-uses` diagnostic |

**Why `Value` stays the source text**: about 90 places in the parser and the rules compute a position or a fix edit as "start of the slice + index in `Value`". They are all correct only while an index in `Value` is an index in the document. If `Value` became the decoded value, each of these places would need a mapping, and one missed place would make a fix write to the wrong bytes of the document. With a second, explicit read, a place that is not changed keeps its old result.

**Why expressions need the decoded value**: an expression uses single quotes for strings, and a single-quoted YAML scalar writes each of them twice. `if: 'github.ref == ''refs/heads/main'''` is a normal spelling of a valid condition. Read as source text, the expression holds `''` and does not parse. Before, `if-cond` reported a syntax error for this condition, and every rule that parses the expression skipped it without a report: `template-injection`, `expr-undefined-var`, `unsound-contains`, `bot-conditions`, `fake-ternary`, and the rules for `secrets`, `env` and `inputs` references.

**What keeps the decoded value**: the string nodes of values (the scalar of a key such as `if:`, `run:`, `name:`, an `env` value, a `with` value, a `cache-mode` value, an entry of `on.<event>.types`). The decoded value is kept only when the scalar is quoted, its bytes differ from the decoded value, and the text between the quotes decodes to it. The last condition means that every kept value can be mapped back. A quoted scalar that continues on the next line is one of these also without escapes: its line break is a space in the decoded value.

Not kept: a node made from a key (a job ID, an input name), and an event name written as a value (`on: "pu\x73h"`). They are listed under "Still open".

**How a scalar is located**: the YAML reader reports the source range of each scalar with text and each alias. A null word, an empty quoted scalar and a block scalar without lines have text too. The start and the slice are two separate results:

- The range gives the start of each scalar with text, also of a null word (`null`, `~`).
- The range gives the slice, without the quotes of a quoted scalar. The exception is a null word: its slice is empty and sits behind the scalar before it. In `a: null`, the value starts at offset 3, and its slice is the empty slice at offset 1.
- The text is read only inside the range, for what the range does not give: the first line of a block scalar, whose slice leaves out the header and the indentation, the blanks that the reader writes as NUL bytes, and the part of a quoted scalar's text that is its decoded value (see "Why the value part is preferred" below).
- An empty scalar without text has no range. Its slice is empty and sits behind the scalar before it. Its start is found by a walk backward from the next token, so the start and the slice can be at different places (see "Still open").

**Why the source is read and not searched**: before, the document was searched for the decoded bytes, with a search of its own for each kind of scalar that does not hold them. Escapes, removed indentation, and line breaks that are a space in the value are such kinds. The search landed on the token that follows, or on later or earlier text that happens to equal the value, and the following scalars were searched from the wrong place. One such scalar gave unrelated text to itself and to its neighbours:

- `run: "echo \"${{ github.event.issue.title }}\""` was not seen by `template-injection`. The same was true for a plain `run:` that continues on the next line, for a `run: |` with an empty first line, and for a `run: >` with an empty line.
- `shell: 'ba''sh'` moved the `run:` of the same step to the text of the next step.
- A `cache-mode` value written as `"\x77rite"` was reported with text from a later line (§2.17).
- A valid plain `if:` on two lines was reported by `if-cond` with the text of the step behind it.
- A `name:` value on two lines in one workflow placed the `uses:` behind it 6 KB later, at another step with the same `uses:`.

**Why the value part is preferred when the source text holds it**: `branches: ["feature\\"]` has the value `feature\`, and `glob-pattern` must report its trailing backslash. The source text `feature\\` would read as an escaped backslash and pass. The first eight bytes of the source text are the value, so the node is those bytes. This also keeps the result that the plain byte search gave for these scalars before.

**Lessons learned**:

- The decoded value can occur inside the source text of its scalar (`''a` holds `'a`), and elsewhere in the document. A match for the decoded bytes is therefore not proof of a position. Each case that was added to the search left another one open.
- Using the source text for every escaped scalar looked simpler and failed an existing `glob-pattern` test. A rule that interprets the content needs the decoded value.
- The escapes that the YAML reader accepts are not the YAML 1.2 list. VYaml rejects `\/` and `\<TAB>` with a parse failure, and it reads `\'` as `'`. The source match must follow the reader, not the YAML specification, so it knows `\'` too. A first version used the YAML 1.2 list only and did not locate `"it\'s"`.
- The line folding is not the one of YAML 1.2 either. Of several empty lines in a plain scalar the reader keeps one line break. It keeps CRLF in the value. VYaml 1.6.2 also recognizes a standalone CR as a line break in a block scalar. A tab before a plain value stays in the value where a key can start in block context: at the start of a line, or behind the indicators `-`, `?` and `:` that start the line (`-\tx`, and `? k` followed by `: \tx`). When only blanks follow that tab on its line, the value starts with the folded line break instead: `- \t` with `x` on the next line gives ` x`. Elsewhere, and in a flow collection, the tab is white space. A tab in the blanks and line breaks behind a plain or block scalar starts no value, because the reader reads it as a part of that scalar or rejects it. The old source search accounted for these differences. The tab was first left to the search for the bytes of the value. A search that skipped a null word or a colon at the start of such a value then found the value in a later scalar: `- \t:[]` followed by `- "\t:[]"` placed the first at the second. A second fix tried every tab in front of a value that starts with white space. It placed the quoted scalar `" "` of `[ "x"\t` followed by `, " " ]` at the tab, which the reader takes as white space in a flow collection. On a run of tabs each try read the rest of the run, so the time to read grew with the square of the length of the run. It also did not try a tab followed by 16 or more blanks, because the reader starts such a value with NUL bytes. The search was then limited to a tab where nothing but spaces and indicators are in front of it on its line, and only the first such tab of a run of white space. That search still tried a tab in the white space behind a plain scalar: `- x`, a line of a blank and a tab, and `- " -"` placed the quoted ` -` at the tab. The search was finally moved past the blanks and line breaks of a plain or block scalar.
- The update from VYaml 1.4.0 to 1.6.1 did not change this. The escapes are the same, and there is still no API for the start position of a scalar, so the source match stays. The update added two behaviours: a nesting limit of 64 (§3.1), and anchors that end with their document.
- VYaml 1.6.2 reports the source range of a scalar and an alias (VYaml#211). The search for the next token and its rules were removed. Four cases that were open were the search starting at the wrong place: a tab in a flow collection, a value behind a colon in front of a flow indicator, a spelling that VYaml decodes in its own way, and a key `::` directly behind a quoted scalar on two lines. A first change kept the search, started it at the range, and took its match only inside the range, which resolved these four. The search and its rules were then removed, and the text is read only where the range does not give the answer. A null word, an empty quoted scalar and a block scalar without lines were still placed by a walk back from the mark of the reader, which is behind the next token and the comments in front of it. `version: ''` followed by a comment line was reported at the end of that comment, and the `''` of `['x64', '']` one column in front of its quote. They are now at the start of their range.

- A field that takes a number or a boolean or an expression (`timeout-minutes`, `continue-on-error`) read its scalar twice: once to try the literal, and once more as a string. The second read starts behind the scalar. A plain scalar is still found there, and an escaped one is not: `timeout-minutes: '${{ fromJSON(''10'') }}'` was reported as "must be number or expression" with text from the next line. The scalar is now read once and passed on.
- Parse-time expression errors were positioned by an index in the decoded value. Behind an escape they pointed too far left, by one column for each escape before them. They are now mapped like the lint positions.
- The comparison "escaped spelling against plain spelling of the same value, with every default rule" found all of the above. A test for one rule would not have shown that thirteen rules skipped the expression without a report.
- A review of the reader found five more cases. Each one is a way for the search to start or stop at the wrong place (C# spec §0.4.5):
  - A skipped node did not move the search position. `author: "\x41"` and then `name: A` gave the name the text and position of the author. The same happened without escapes (`author: A`, `name: A`).
  - The slice and the quoting of one scalar were asked in two orders. Asked after the slice, the quoting was searched from behind the scalar, and an escaped job ID was reported as not quoted.
  - `#` inside a quoted scalar was read as the start of a comment, so an escaped scalar later on the same flow line was not a candidate.
  - `\` at the end of a line that is followed by an empty line: the YAML reader keeps one line feed for the escaped break and one for each empty line. YAML 1.2 keeps none for the escaped break. The source match follows the reader.
  - A decoded value that occurs inside its own source text (`"\\"` holds `\`) gave a start position inside the scalar and not its opening quote.
- The skipped node was one case of a wider rule: every scalar must move the search position, and a known key did not. The parser matches a known key by its decoded bytes and does not read its slice. Its value was then searched from before the key, and a value whose text occurs in the key was found in the key. `shell: sh` was located at the `sh` of `shell`, `password: pass` at the key, and `default: a` at the `a` of `default`. This is independent of escapes and older than this work. Three expected outputs of the actionlint corpus had these key positions in them. With the fix they are equal to the positions that actionlint reports.
- The range of an escaped string node had the length of the decoded value, so it stopped inside the scalar: `"\x77rite"` is 8 bytes, and the range had 5. The range of a quoted string node now has the length of its source text. The tests of the first fix checked only where a range starts.
- A second review found that the corrected range was still wrong for a quoted scalar on more than one line: the length was right, and the end stayed on the first line with a column counted from all bytes. The end line and end column are now taken from the source text. The same input showed an older fault: a double-quoted scalar without escapes that continues on the next line was not found at all, because its line break is a space in the decoded value, and it was located at the tokenizer mark. It is now matched like an escaped scalar.
- A value that the parser checks against a closed set (`cache-mode`, `on.<event>.types`) was stored on its own path and did not keep its decoded value, so `UnescapedValue` returned the source text for it. One helper now stores every value node.
- VYaml can decode a long run of blanks in a scalar to NUL bytes and blanks. A run of 17 blanks in a plain scalar, or of 33 in a quoted scalar, is the shortest that does it (C# spec §0.4.5). Such a scalar was not found, and its place was a guess near the position of the reader. The parse-time checks read the NUL bytes. When the text after the scalar was long enough, `template-injection` did not see an expression in a `run:` with a run of 17 spaces. A valid `if:` with such a run got an expression parse error. An anchor behind such a scalar on the same line was reported at the wrong place when the text of the scalar held `#`. A first fix matched each NUL byte with any blank. It wrote blanks over NUL bytes of the text, and it found the scalar of `[~ , "~\0,"]` at the null word before it. The match now takes only a run of 16 or more NUL bytes as blanks, the size of the smallest buffer of VYaml, and the reader gives the value with the blanks of the text.
- A null word did not move the search position, so the next scalar was first compared with the text at the null word. When the null word and the text after it spelled the value, the scalar was found there: `- ~ #x` followed by `- "~ #x"`, `- ~` followed by `- "~ -"`, and `[~ , "~ ,"]`. A first fix did not take such a match as plain when the value had a `#` after a blank or a line break, because such a `#` starts a comment. It did not cover an indicator at the start of the next line, or a flow indicator. VYaml gives the word of a null, so the reader now finds the word when it leaves the null, and the search continues behind it. A block scalar without lines did not move the search position either, and its header with the next line spelled the next value: `- >` followed by `- "> -"`. A first fix did not try such a header as plain text. In a flow collection VYaml reads the same text as a plain scalar, so in `[>\n, ">"]` the plain `>` was placed at the quoted one. A second fix searched for the header when the reader left a null with an empty value, because a block scalar without lines seemed to be the only such null. VYaml also gives one for a tab after `- ` with no text behind it, and the search then went on to the header of a later block scalar. In `- \t` followed by `- |-`, the slice of the block scalar started in its last line. In a list of such nulls, each search read on to the end of the list, so the time to read the list grew with the square of its length. The reader now moves the search position to the start of the line of the tokenizer mark, which holds the next token (C# spec §0.4.5). For an empty key at a tab, that line starts in front of the tab, and `\t: "\t"` placed the quoted value at the tab of the key. There the reader moves the search position to the mark, which is behind the colon. That move first took a key `-` in front of the colon for an indicator, and in `a: |` followed by `-: x` the key was searched behind itself. It also took a key `:` for the colon: when the null ends a deeper collection, the mark is behind the key of `:: x` on the next line. The colon now needs white space behind it. The rule for `#` stays for a search that starts in front of a null word.
- In a flow collection, a colon in front of a flow indicator is a value indicator (`{a:, b: 1}`, `{"a" :[b]}`). The search did not skip it, so the value behind it was searched by its bytes and could be found in a comment or a tag before it. The colon is now skipped when the text there is not the value, because outside a flow collection the same colon can start a plain scalar.
- An empty quoted scalar was skipped only when white space, a flow indicator or a colon followed it. VYaml also starts a comment at a `#` directly behind the closing quote, so in `- ''#a` followed by `- a` the second `a` was searched by its bytes and found in the comment. The skip now also takes a `#` there.
- An empty double-quoted scalar can also be spelled with escaped line breaks: `"\`, a line break, and `"`. The search skipped only `''` and `""`, so the value behind such a scalar was searched by its bytes. It could be found in a comment, and a quoted value lost its quoting. The skip now takes every spelling of an empty quoted scalar.
- The search skipped an anchor to the next white space or flow indicator. VYaml ends the name of an anchor at the first byte that is not a letter, a digit, `-` or `_`, so in `&a:x` the plain scalar `:x` follows the name directly. The search skipped `:x` with the name and found the value by its bytes in a comment or a tag in front of it. In a list of such items each search read to the end of the document, so the time to read grew with the square of its length. The search now ends the name where VYaml does. The digit test of VYaml also takes the control bytes 0x10 to 0x19, and a first fix that left them out ended such a name too early.
- A value `:` in `- [a:]` followed by `- ":"` was placed at the colon in the flow sequence, and the anchor name fix gave `[&a:]` and `[*a:]` the same result. No plain scalar ends with a colon that a flow indicator follows directly: in a flow collection VYaml reads that colon as a value indicator, and outside one it reads the flow indicator into the plain scalar. The search now does not take such a match.

**Still open**:

- **Parse-time expression errors in a block scalar or a plain scalar on several lines**: they are positioned by an index in the decoded value, counted from the first line. The errors that lint rules report are at the right line.
- **Closed value sets and names in rules**: `shell`, `runs-on` labels and similar values are compared as written, so `shell: "\x62ash"` is not recognised as `bash`. Parse-time validation reads the decoded value already. These spellings are possible and not usual.
- **Keys and permission scope values**: they are source slices without a string node. Known keys are matched by their decoded bytes at parse time. A user-defined key (an `env` name, a job ID) shows its escapes. A string node that is made from a key, and an event name written as a value (`on: "pu\x73h"`), do not keep a decoded value either.
- **Shell text of a `run:` script outside expressions**: the shell quoting around an expression is read from the decoded value (linter spec §5.8.13). Other shell analysis still reads the source text: the heredoc check reads the document, and `unredacted-secrets` reads the script as written when it looks for a printed variable.
- **Start of an empty scalar without text**: the YAML reader gives it no range, so its start comes from a walk backward from the next token. The start can land behind a comment or a comma that follows the key: in `y:` followed by a comment line, the start is at the end of the comment, and in `{a: , b: c}`, it is behind the comma. Its slice is behind the key in both cases.

### 2.7 Permissions

- **scalar form**: `read-all` / `write-all` / `{}`
- **mapping form**: scope -> value dictionary

### 2.8 Env

- **expression form**: Entire `env` is `${{ }}`
- **mapping form**: variable name -> value dictionary

### 2.9 Defaults

- Only `run` key (required)
- Inside `run`: `shell?`, `working-directory?`

### 2.10 Concurrency

- **scalar form**: group name only
- **mapping form**: `group` (required), `cancel-in-progress?`, `queue?`
- `queue` literal values are `single` or `max`; expression-bearing string values are also accepted and are validated at parse time for expression syntax and expression semantic/context-property rules. Only the literal `single`/`max` domain check is skipped for expression-bearing strings.
- `queue: max` with `cancel-in-progress: true` in the same section is an error, because GitHub rejects the workflow. The check applies only when both values are literals: GitHub does not document the result for an expression, and its own language service does not evaluate one here. The error is reported at the `queue` value, and the section stays in the AST with both values.

### 2.11 Environment

- **scalar form**: name only
- **mapping form**: `name` (required), `url?`, `deployment?`

### 2.12 Runner (runs-on)

- **scalar / sequence**: label specification
- **mapping**: `labels` + `group`
- **expression**: labels specified via `${{ }}`

A static label that becomes empty after trailing line breaks are removed is a syntax error.

### 2.13 Strategy / Matrix

Strategy: `matrix?`, `fail-fast?`, `max-parallel?` (> 0)

Matrix:
- **expression form**: Entire value is `${{ }}`
- **mapping form**: `include?`, `exclude?`, custom rows
- Custom row: expression or array of values

### 2.14 Container / Services

Container: `image` (required), `credentials?`, `env?`, `ports?`, `volumes?`, `options?`

- **scalar form**: image name only
- **mapping form**: all fields above

Services: Dictionary of named Services. Each Service has a Container.

Credentials: `username` + `password` (both required), or expression.

### 2.15 WorkflowCall (job-level reusable workflow)

`uses` (required), `inputs?` (`with:`), `secrets?` (mapping or `"inherit"`). On GitHub.com, `$/` introduces a self-repository reusable-workflow reference resolved at the exact running commit. Its valid form is `$/.github/workflows/{filename}`; subdirectories beneath `.github/workflows` are not supported. GitHub Enterprise Server does not support this runtime syntax, while the parser continues to preserve and classify the raw value.

### 2.16 ActionMetadata (action.yml / action.yaml)

| Field | Type | Required | Description |
|---|---|---|---|
| Name | StringNode? | - | `name:` |
| Description | StringNode? | ✓ | `description:` — must be present; parser emits error if missing |
| Inputs | map[string, ActionMetadataInput]? | - | `inputs:` mapping |
| Outputs | map[string, ActionMetadataOutput]? | - | `outputs:` mapping |
| Runs | ActionMetadataRuns? | ✓ | `runs:` — must be present; parser emits error if missing |
| Branding | ActionMetadataBranding? | ✓ | `branding:` (icon, color) |
| Range | TextRange | ✓ | Source range |

Required-key validation: When parsing in action-metadata mode, the parser checks that `description` and `runs` are present at the root level. Missing keys emit error diagnostics with position `1:1`.

YAML anchors are an error in action metadata (§3.1.1).

---

### 2.17 CacheMode

`cache-mode` sets the level of GitHub Actions cache access. It is valid at the workflow top level and on a job, including a job that calls a reusable workflow. A job value overrides the workflow value for that job.

- The value is a literal string: `read`, `write`, `write-only`, or `none`. The comparison is case-sensitive.
- Expressions are not accepted. The context availability table in the GitHub Docs lists no contexts for `cache-mode` or `jobs.<job_id>.cache-mode`, so a `${{ }}` value is reported as an invalid value like any other string outside the set.
- Validity follows the decoded YAML scalar, not the source text. `cache-mode: "\x77rite"` is the value `write`. The invalid-value message shows the decoded value.
- `CacheModeKind` uses `Unspecified` for an absent key and `Invalid` for a malformed value. Its valid values are `Read`, `Write`, `WriteOnly`, and `None`. Rules use the kind to determine whether a job inherits the workflow value.
- A scalar keeps its node and location even if its value is invalid. A sequence or mapping has no scalar node.
- An absent key leaves the field empty. The parser does not compute the trigger-dependent default that GitHub applies.
- In action-metadata mode `cache-mode` is not a root key and is reported as an unexpected key.

| Condition | Message |
|---|---|
| Value outside the set, at workflow level | `workflow cache-mode '{value}' is invalid; must be one of read, write, write-only, none` |
| Value outside the set, on a job | `jobs.'{job_id}'.cache-mode '{value}' is invalid; must be one of read, write, write-only, none` |
| Sequence or mapping value | `workflow cache-mode must be string` / `jobs.'{job_id}'.cache-mode must be string` |

**Why the kind is stored separately**: a string node holds the scalar's source text (§2.6), and for a double-quoted scalar with escapes that text is not the value: `"\x77rite"` has the source text `\x77rite`. Comparing the node's text with `write` would reject a valid value, and the lint check that depends on the value would see nothing. The value set is closed, so it is classified from the decoded scalar at parse time.

**Location of an escaped value**: the node and its diagnostics are located at the value, as for any other spelling. An earlier version located such a value at the `cache-mode` key, because the reader could not find an escaped scalar in the source. That fallback was removed when the reader learned to find it (§2.6).

**Why the key needs explicit handling**: job keys are dispatched through a table generated from the GitHub Docs. When the docs add a key, the table recognizes it before the parser knows how to read its value. A recognized key whose value is not consumed makes the parser read that value as the next key, and one valid line then produces several unrelated errors. A recognized job key with no dedicated handling must therefore skip its value.

## 3. Parse Algorithms

### 3.1 Basic Design

- **Hand-written recursive descent** over YAML event stream
- Parser depends only on the YAML adapter's read contract
- Errors are accumulated; **parsing does not abort** (multi-error recovery)
- **Nesting limit**: a document with more than 64 levels of mappings and sequences is a fatal `yaml parse failure`. The limit is the default of the YAML reader (VYaml 1.6.0 and later, `MaxDepth`). Seiton keeps the default: it bounds the recursion of the parser on untrusted input, and GitHub rejects a workflow long before this depth. Before VYaml 1.6.0 there was no limit.

### 3.1.1 YAML Anchor and Alias Support

YAML anchors (`&name`) and aliases (`*name`) are supported as a current contract feature. In action metadata, each anchor is an error.

#### Scope

Anchor and alias resolution is handled transparently by the YAML adapter layer.
The parser core receives an event stream where every `*alias` has been expanded to the full
event sequence of the referenced anchor — the parser core never sees raw `Alias` events.

Supported anchor targets:

| Anchor target | Example |
|---|---|
| Scalar | `env: &my_val ubuntu-latest` / `runs-on: *my_val` |
| Sequence | `paths: &paths [src/**]` / `paths: *paths` |
| Mapping | `env: &envs {FOO: bar}` / `env: *envs` |
| Step mapping | `- &step run: echo hello` / `- *step` |
| Job mapping | `job1: &base_job ...` / `job2: *base_job` |
| Nested usage | Anchors can be used anywhere a scalar, sequence, or mapping is valid |

#### Constraints

- **YAML merge key `<<`** is not supported. Any `<<:` key produces a `does not support merge key '<<'` error.
- **Recursive anchors** (an alias that directly or indirectly references itself) produce parser diagnostics rather than a hang or fatal error. An alias of an anchor on the document root is one of them, because every node is in the root.
- **Undefined aliases** (aliases for which no anchor was defined) produce a `yaml parse failure` fatal error.
- **Alias as a copy**: an alias has the same effect as a copy of its node at the place of the alias. This includes nodes that the parser reports and skips (unknown keys, duplicate keys, nodes of a wrong type): an anchor in such a node can be used, and an alias in it uses its anchor. Diagnostics of the copy are at the anchored node.
- **Anchors in action metadata** are an error at the `&`, one for each anchor: `anchor "name" is not allowed in action metadata. the runner does not support YAML anchors there`. The document kind decides (§1.1.2). It makes no difference whether the anchor is used, what it is on (a value, a key, the root, a null), or whether the parser skips its node. An alias has no error of its own, because it cannot exist without an anchor. The error replaces the warning for an unused anchor. Aliases are still expanded, so the other diagnostics are those of the expanded document.
  - **Why**: GitHub supports anchors in workflows since 2025-09-18, but the runner reads action metadata with anchors turned off. It fails the job before the first step with `Anchors are not currently supported. Remove the anchor 'name'`. This is the source of runner 2.338.2 (2026-10-26, `ActionManifestManager` and `YamlObjectReader`), and a job with runner 2.338.0 failed this way on 2026-10-25.
  - The `yaml_anchor_in_action` project of the actionlint test data has anchors in an `action.yaml`, and expects no error for a workflow that uses it. The runner rejects it.
- **Limits**: aliases of aliases grow exponentially, so a small file can need any amount of memory, time, and stack. An event of an alias over a limit is a fatal `yaml parse failure` at the alias in the source that is being expanded. Documents without aliases have only the nesting limit (§3.1).

  | Limit | Value | What counts | Message |
  |---|---|---|---|
  | Nodes | 50,000 | Each event of the document up to this one, with a copy for each alias | `The alias expansion exceeds the maximum allowed 50000 YAML nodes` |
  | Text | 15 MB | The UTF-8 bytes of the scalars that aliases stand for | `The alias expansion exceeds the maximum allowed 15 MB of text` |
  | Depth | 64 levels | The levels around the event, with a copy for each alias | `The nesting depth exceeds the maximum allowed depth of 64` |

  - **Why 50,000**: it is the limit of GitHub (`c_maxYamlNodes` in `YamlObjectReader` of `actions/runner`, read on 2026-12-02), and both count the same events. A workflow over it does not run on GitHub. The largest of 2,154 workflow and action files had 5,038, and aliases made a file at most 3.26 times as large. A limit for the number of aliases would reject valid files.
  - **Why 15 MB**: the number of nodes does not limit the size of a scalar that is used again. GitHub allows 10 MB, with two bytes for a UTF-16 code unit (`MaxResultSize`, a default that can be changed). A code unit has at most three bytes in UTF-8, so text over 15 MB is also over the limit of GitHub.
  - **Why 64**: the document with a copy for each alias has this limit from the YAML reader. GitHub allows 50.
  - The limits of GitHub are from its source. They are not in its documentation, and were not tested on GitHub.
- **Null scalar anchors** (e.g. `env: &name` with no value) are handled gracefully — the adapter returns empty bytes instead of throwing.
- Parser core does not directly access anchor/alias graph structures; all resolution is owned by the adapter layer.

#### Error recovery

| Situation | Recovery |
|---|---|
| Undefined alias (`*name` with no matching `&name`) | `yaml parse failure` fatal diagnostic |
| Unresolvable alias in adapter | Surface as `Alias` event; parser core reports type-mismatch diagnostic and skips |
| YAML merge key `<<` | `does not support merge key '<<'` diagnostic; value is skipped |
| Recursive anchor | Deterministic parse diagnostics (no hang) |
| Alias over a limit | `yaml parse failure` fatal diagnostic at the alias |
| Anchor in action metadata | Error at the anchor; aliases are still expanded |
| Null scalar with anchor (`key: &name`) | Adapter returns empty span; parser reports structural error (e.g. "env must be mapping") |

#### Fatal Parse Explanatory Hints

When a YAML fatal parse occurs, the parser may augment the `yaml parse failure` diagnostic with a `Help` field containing an explanatory hint for common authoring mistakes. This is NOT recovery — the parse still fails fatally and no AST is produced.

Currently supported hints:

| Pattern | Condition | Help message |
|---|---|---|
| Plain scalar colon-space in `run:`/`script:` | Error line or nearby lines contain a `run:` or `script:` key whose plain scalar value contains `: ` | Explains that the `: ` is invalid in a plain scalar and suggests quoting or block scalar (`\|`) |
| Step-level duplicate known key | Second occurrence of a step mapping key (`run`, `uses`, `with`, `env`, etc.) | Explains that YAML mapping keys must be unique; for `env`, suggests merging into a single `env:` block |

Constraints:

- Hints fire only when the parser has a reliable fatal position from the YAML library (for C# VYaml integration, parseable `Line:`, `Col:`, and `Idx:` markers)
- Hints fire only when all heuristic conditions are met (key match + plain scalar + `: ` presence)
- Hints do not fire for quoted scalars, block scalars, or values without `: `
- YAML node properties before the scalar value (for example `&anchor`, `!tag`) are ignored when deciding whether the value is plain vs quoted/block
- YAML flow indicators (`[`, `{`) and alias indicators (`*`) at value position are recognized as non-plain-scalar and excluded
- Inline comments are excluded from the colon-space check; only the scalar value itself is considered
- Empty/comment-only values such as `run: # note` do not qualify as plain scalars for this hint
- The fatal parse diagnostic is unchanged; hint is additive via the `Help` field
- Hint detection scans the error line and up to 3 lines above the error position

### 3.2 Workflow Top-Level Parse

```
ParseWorkflow(utf8Yaml) -> ParseResult
  1. reader.SkipHeader()
  2. expect MappingStart -> workflow root
  3. mapping traversal:
     switch by key:
       "name"         -> parseString -> workflow.Name
       "run-name"     -> parseString -> workflow.RunName
       "on"           -> ParseEvents -> workflow.On
       "permissions"  -> ParsePermissions -> workflow.Permissions
       "env"          -> ParseEnv -> workflow.Env
       "defaults"     -> ParseDefaults -> workflow.Defaults
       "concurrency"  -> ParseConcurrency -> workflow.Concurrency
       "cache-mode"   -> ParseCacheMode -> workflow.CacheMode
       "jobs"         -> ParseJobs -> workflow.Jobs
       other          -> UnexpectedKey error + SkipValue
  4. Required key validation: error if "on" or "jobs" missing
  5. return ParseResult(workflow, diagnostics, hasFatalError)
```

**File size.** A workflow file of more than 512,000 bytes gets an error at line 1, column 1. GitHub documents "A workflow file larger than 500 KB will not start runs." It does not give the byte count, so Seiton uses the larger reading (500 × 1024). Action metadata is not checked, because the limit is documented for files in `.github/workflows`.

### 3.3 Mapping Traversal Pattern

Generic routine:

```
ParseMapping(sectionName, allowEmpty, caseSensitive):
  1. null scalar -> allowEmpty ? ok : error "should not be empty"
  2. expect MappingStart
  3. duplicate detection via seen keys (lower-case if case-insensitive)
  4. for each key:
     a. parseString to read key
     b. "<<" (YAML merge key) -> error
     c. duplicate check -> error if dup
     d. yield (id, keyNode, valueEvent) to caller
  5. if not allowEmpty and 0 entries -> error
```

### 3.4 Events Parse (`on:` Section)

`on:` takes 3 forms:

1. **scalar**: `on: push` -> single event
2. **sequence**: `on: [push, pull_request]` -> multiple events
3. **mapping**: `on: { push: { branches: [main] } }` -> events with config

```
ParseEvents(node):
  switch kind:
    Scalar  -> parseEventWithNoConfig(scalar) -> [Event]
    Sequence -> for each item: parseEventWithNoConfig(scalar) -> [Event]
    Mapping  -> for each entry:
      switch eventName:
        "schedule"            -> ParseScheduleEvent
        "workflow_dispatch"   -> ParseWorkflowDispatchEvent
        "repository_dispatch" -> ParseRepositoryDispatchEvent
        "workflow_call"       -> ParseWorkflowCallEvent
        "image_version"       -> ParseImageVersionEvent
        other                 -> ParseWebhookEvent
```

#### 3.4.1 parseEventWithNoConfig

When the scalar is an event name:
- `"schedule"` -> error (mapping required)
- `"repository_dispatch"` / `"workflow_dispatch"` / `"workflow_call"` / `"image_version"` -> empty typed event
- other -> `WebhookEvent { Hook = name }`

For mapping form of `image_version`:
- `names` -> sequence of scalar
- `versions` -> sequence of scalar
- other -> unknownOptionWithSuggestion (candidates: `names`, `versions`)

#### 3.4.2 WebhookEvent Parse

```
ParseWebhookEvent(name, configNode):
  mapping traversal:
    "types"            -> parseStringOrStringSequence
    "branches"         -> parseWebhookEventFilter
    "branches-ignore"  -> parseWebhookEventFilter
    "tags"             -> parseWebhookEventFilter
    "tags-ignore"      -> parseWebhookEventFilter
    "paths"            -> parseWebhookEventFilter
    "paths-ignore"     -> parseWebhookEventFilter
    "workflows"        -> parseStringOrStringSequence   (workflow_run only)
    other              -> unknownOptionWithSuggestion
```

#### 3.4.2a Unknown Key Suggestion and Auto-Fix

When any key is unknown (not in the section's allowed key set), the parser performs case-insensitive distance-based matching against valid key names for that section. This applies to **every** section of the parser. The exception is a key that is spelled right but is not allowed where it is, such as `with` on a `run:` step. It gets no suggestion.

**Contract:**
- When a close match is found: diagnostic includes `did you mean "{suggestion}"?` before the expected key list, and carries a `DiagnosticFix` that replaces the unknown key with the suggested key. A document with an anchor or an alias below the root gets the diagnostic without the fix (Linter spec §8.5).
- When no match is within threshold: plain `expected one of {list}` message with no suggestion or fix.
- For unknown events with a suggestion, the URL reference is **always included**.
- Message ordering: `did you mean "{suggestion}"?` always comes before `expected one of {list}`.

This is an error-path-only feature; distance computation does not affect parse performance on valid inputs.

#### 3.4.3 Exclusive Filter Validation

Validate after mapping traversal:
- `branches` and `branches-ignore` are mutually exclusive
- `tags` and `tags-ignore` are mutually exclusive
- `paths` and `paths-ignore` are mutually exclusive

#### 3.4.4 Activity Types Validation

Validate against the per-event allowed activity type table.

### 3.5 Permissions Parse

```
ParsePermissions(node):
  if Scalar -> All = parseString
  if Mapping -> for each entry:
    Scopes[id] = { Name = key, Value = parseString(val) }
```

### 3.6 Env Parse

```
ParseEnv(node):
  if Scalar -> Expression = parseExpression (verify entire value is ${{ }})
  if Mapping -> for each entry: Vars[id] = { Name = key, Value = parseString(val, allowEmpty) }
```

**Note**: If the `env:` value is a plain string (not `${{ }}`), it is an error ("expecting ${{ }} expression or mapping").

### 3.7 Defaults Parse

```
ParseDefaults(node):
  mapping traversal:
    "run" -> ParseDefaultsRun(val):
      "shell" -> parseString
      "working-directory" -> parseString
      other -> unexpectedKey
    other -> unexpectedKey
  run is nil -> error "defaults should have run"
```

### 3.8 Concurrency Parse

```
ParseConcurrency(node):
  if Scalar -> group = parseString
  if Mapping:
    "group" -> parseString
    "cancel-in-progress" -> parseBool
    "queue" -> parseString; if plain literal, value must be `single` or `max`
    other -> unexpectedKey
  queue is literal `max` and cancel-in-progress is literal true -> error
  group is nil -> error
```

### 3.9 Jobs Parse

```
ParseJobs(node):
  mapping traversal (case-insensitive):
    for each entry: jobs[id] = ParseJob(keyNode, valNode)
```

### 3.10 Job Parse

```
ParseJob(id, node):
  mapping traversal:
    "name"             -> parseString
    "needs"            -> scalar or sequence of strings
    "runs-on"          -> ParseRunsOn
    "permissions"      -> ParsePermissions
    "environment"      -> ParseEnvironment
    "concurrency"      -> ParseConcurrency
    "outputs"          -> ParseOutputs
    "env"              -> ParseEnv
    "defaults"         -> ParseDefaults
    "if"               -> parseString
    "steps"            -> ParseSteps
    "timeout-minutes"  -> parseTimeoutMinutes (Float, > 0)
    "strategy"         -> ParseStrategy
    "continue-on-error" -> parseBool
    "container"        -> ParseContainer
    "services"         -> ParseServices
    "cache-mode"       -> ParseCacheMode
    "uses"             -> parseString -> WorkflowCall.Uses
    "with"             -> mapping -> WorkflowCall.Inputs
    "secrets"          -> "inherit" or mapping -> WorkflowCall.Secrets
    recognized key without handling -> SkipValue
    other              -> unexpectedKey

  Post-validation:
    if uses present:
      if stepsOnlyKey present -> error
        (runs-on, environment, outputs, env, defaults, steps,
         timeout-minutes, continue-on-error, container are invalid for reusable workflows)
    else:
      steps missing -> error "steps is missing"
      runs-on missing -> error "runs-on is missing"
      callOnlyKey (with, secrets) present -> error
```

#### 3.10.1 Allowed Keys for Reusable Workflow Calls

Keys allowed when calling via `uses`:
- `name`, `uses`, `with`, `secrets`, `needs`, `if`, `permissions`, `concurrency`, `strategy`, `cache-mode`

All other keys produce a `stepsOnlyKey` error.

### 3.11 Steps Parse

```
ParseSteps(node):
  expect SequenceStart, not empty
  for each item: ParseStep(item)
```

### 3.12 Step Parse

Per-form allowed keys and unexpected-key descriptions are generated from the **`step-schema` dataset** (`StepSchema.g.cs`). The `expected-keys` dataset still provides the union of all documented step keys for the generic `step` section only.

**Primary forms (one per step mapping):** `run`, `uses`, `wait`, `wait-all`, `cancel`, `parallel`. **`background`** is a modifier allowed only on `run` / `uses` forms (same object).

**`StepParseContext` (GitHub runtime constraints):** `ParseStep` / `ParseSteps` take a context that reflects where the step appears. Raw JSON Schema allows recursive `parallel` items; GitHub’s runtime validator is stricter (verified 2026-06-26).

| Context | Allowed primary | `background` modifier | `if:` modifier | `timeout-minutes` |
|---------|----------------|---------------------|----------------|-------------------|
| `WorkflowJobStep` (`jobs.*.steps`) | all six primaries | `run` / `uses` only | `run` / `uses` only; **not** on `parallel` / `wait` / `wait-all` / `cancel` (D21, verified 2026-06-27) | allowed |
| `ParallelChild` (`parallel` array items) | `run` / `uses` only | not allowed (implicit background) | allowed on child `run` / `uses` | allowed |
| `CompositeActionStep` (`runs.steps`) | `run` / `uses` only | not allowed | allowed on child `run` / `uses` | not allowed. GitHub's runner fails to load the action with `Unexpected value 'timeout-minutes'` (verified 2026-12-07) |

Disallowed keys emit: `has unexpected key "…" for step in parallel group` or `… for step in composite action`, with the key list of that context. The composite list omits `timeout-minutes`. Control-step `if:` emits: `has unexpected key "if" for …. "if" is not supported on parallel, wait, wait-all, or cancel steps`.

```
ParseStep(node, context):
  single-pass mapping dispatch (Utf8MappingDispatch + StepSchema):
    detect primary form + optional background modifier (per context)
    parse values per StepSchema valueKind
    parallel -> ParseSteps(..., ParallelChild)
    composite runs.steps -> ParseSteps(..., CompositeActionStep)
    missing primary -> context-specific hint (workflow includes parallel controls; restricted contexts run/uses only)
    unexpected keys -> StepSchema unexpectedKeyDescription per form, or context message when restricted
```

Step-level known keys use duplicate detection identical to job-level known keys: first occurrence wins, duplicate occurrences emit a non-fatal error and skip the value node. Duplicate diagnostics use the dotted-path prefix (Principle 5) and include a `Help` hint explaining how to merge keys.

**Notes:**

- Bare `wait-all:` with no trailing file newline hung VYaml before 1.4.0; fixed upstream. Seiton requires VYaml ≥ 1.4.0.
- Restricted-context diagnostics materialize the mapping key name before advancing the YAML reader past the key scalar (the reader reuses scalar buffers; reporting after `Read()` can corrupt hyphenated keys such as `wait-all`).
- Control-step `if:` (D21): GitHub rejects `if` on `parallel` / `wait` / `wait-all` / `cancel` primaries even though raw JSON Schema lists `if` in those forms. Seiton reports at end-of-step (or immediately when `if` follows a resolved control primary) and does not retain `Step.If` on the AST.
- `run` expression length. An expression over 21,000 UTF-16 code units produces an error at the `run` key. A single expression is measured after trimming whitespace inside the delimiters. A script that combines expressions with literal text is measured as the generated `format()` expression, including escaping in its literal text. Physical CRLF in YAML normally counts as one line break. If the scalar source contains a bare CR, Seiton keeps the line break lengths returned by the YAML reader, which can make a mixed-ending script count longer near the limit. Explicit quoted escapes count as their decoded characters. A script with no expression skips this check. The same check applies to composite steps. GitHub rejected a workflow with an overlong expression in an interpolated script. For a composite step, the runner at v2.338.2 reads the action manifest with its legacy reader. That reader builds the same `format()` expression and does not check its length. The expression parser rejects the expression when the step is evaluated, so the action loads and that step fails. The newer reader checks the length while it loads, but it runs only when the runner compares the two readers, and the runner then still uses the legacy result. No composite action was run on GitHub. [GitHub run evidence](https://github.com/guitarrapc/seiton/blob/91bebc083935ae50df4bba6b88993fcc0b2b0c96/.github/docs/plans/plan_follow_github_actions_spec_2026_12.md#6-verification) [Legacy template reader](https://github.com/actions/runner/blob/v2.338.2/src/Sdk/DTObjectTemplating/ObjectTemplating/TemplateReader.cs#L595-L619) [Reader selection](https://github.com/actions/runner/blob/v2.338.2/src/Runner.Worker/ActionManifestManagerWrapper.cs#L375-L386) [Length check at evaluation](https://github.com/actions/runner/blob/v2.338.2/src/Sdk/DTExpressions2/Expressions2/ExpressionParser.cs#L443-L445)
- Step `timeout-minutes` (verified 2026-12-07): the docs say "`timeout-minutes` must be a positive integer" and "Maximum: 360". GitHub runs other values without an error: `1.5` timed out after 1 minute, and `400` ran. Seiton warns for a literal with a fraction and for a literal above 360. An expression and a value of 0 or less (an error) get no warning. Job `timeout-minutes` is not checked: the docs give no maximum for it, and the job limit depends on the runner.

#### 3.12.1 ExecAction Parse

```
parseStepExecAction(entries, isDocker):
  "uses" -> parseString
  "with" -> mapping:
    if isDocker:
      "entrypoint" -> Entrypoint
      "args"       -> Args
      other        -> Inputs[id]
    else:
      all          -> Inputs[id]
  other than common keys -> unexpectedKey
```

#### 3.12.2 ExecRun Parse

```
parseStepExecRun(entries):
  "run"               -> parseString
  "shell"             -> parseString
  "working-directory" -> parseString
  other than common keys -> unexpectedKey
```

### 3.13 RunsOn Parse

```
ParseRunsOn(node):
  if expression(${{ }}) -> Runner { LabelsExpr }
  if Scalar or Sequence -> labels = parseStringOrStringSequence
  if Mapping:
    "labels" -> expression or stringOrSeq
    "group"  -> parseString
    other    -> unexpectedKey
```

### 3.14 Environment Parse

```
ParseEnvironment(node):
  if Scalar -> Name = parseString
  if Mapping:
    "name"       -> parseString (required)
    "url"        -> parseString
    "deployment" -> parseBool
    other -> unexpectedKey
  name is nil -> error
```

### 3.15 Strategy / Matrix Parse

```
ParseStrategy(node):
  "matrix"       -> ParseMatrix
  "fail-fast"    -> parseBool
  "max-parallel" -> parseInt (> 0)
  other -> unexpectedKey

ParseMatrix(node):
  if Scalar -> expression
  if Mapping:
    "include" -> parseMatrixCombinations
    "exclude" -> parseMatrixCombinations
    other     -> custom row:
      if Scalar -> expression
      if Sequence -> [parseRawYAMLValue(item)]
```

### 3.16 Container Parse

```
ParseContainer(section, node):
  if Scalar:
    if NullTag:
      if explicitNull (source contains "null" or "~") -> return nil (no error)
      else (implicit empty, e.g. `container:`) -> error "image should not be empty"
    else -> Image = parseString
  if Mapping:
    "image"       -> parseString (required)
    "credentials" -> ParseCredentials
    "env"         -> ParseEnv
    "ports"       -> stringSequence
    "volumes"     -> stringSequence
    "options"     -> parseString
    other -> unexpectedKey
  image nil -> error
```

### 3.17 Services Parse

```
ParseServices(node):
  if expression -> Services { Expression }
  if Mapping:
    for each entry:
      services[id] = Service { name, ParseContainer("services", val) }
```

### 3.18 Credentials Parse

```
ParseCredentials(node):
  if expression -> Credentials { Expression }
  if Mapping:
    "username" -> parseString (required)
    "password" -> parseString (required)
    other -> unexpectedKey
  both nil -> error
```

---

## 4. Scalar Parsing Helpers

### 4.1 parseString

```
parseString(node, allowEmpty):
  expect Scalar
  if !allowEmpty && value == "" -> error
  return StringNode { Value, Quoted, Range }
```

### 4.2 parseBool

```
parseBool(node):
  if tag == !!str -> parseExpression -> BoolNode { Expression }
  if tag == !!bool -> BoolNode { value == "true" }
  else -> error
```

### 4.3 parseInt

```
parseInt(node):
  if tag == !!str -> parseExpression -> IntNode { Expression }
  if tag == !!int -> parse int literal -> IntNode { Value }
  else -> error
```

### 4.4 parseFloat

```
parseFloat(node):
  if tag == !!str -> parseExpression -> FloatNode { Expression }
  if tag == !!int or !!float -> parse float literal -> FloatNode { Value }
  else -> error
```

### 4.5 parseExpression

```
parseExpression(node, expecting):
  verify value matches ${{ ... }} form
  if not -> error "expecting ${{ }} or {expecting}"
  return StringNode
```

### 4.6 mayParseExpression

```
mayParseExpression(node):
  if tag is !!str and value is ${{ ... }} -> return StringNode
  otherwise -> return null
```

### 4.7 parseStringOrStringSequence

```
parseStringOrStringSequence(section, node, allowEmpty, allowElemEmpty):
  if Scalar:
    if null tag && allowEmpty -> []
    else -> [parseString]
  if Sequence:
    for each item: parseString
```

### 4.8 Scalar Tag Information

The parser uses tag information (`!!str`, `!!bool`, `!!int`, `!!float`, `!!null`) obtained from the YAML library, normalized into a custom enum. For libraries that do not provide tag information, fallback estimation is performed based on value content (`"true"` / `"false"` / numeric patterns).

---

## 5. Error Recovery Strategy

### 5.1 Basic Policy

1. Do **not stop** parsing on a single error
2. Errors beyond mapping/sequence boundaries are recovered via subtree skip
3. Return as many diagnostics as possible

### 5.2 Recovery by Pattern

| Situation | Recovery |
|---|---|
| Unknown key | error + SkipCurrentNode for value. Includes Levenshtein suggestion ("did you mean") when a close match is found (§3.4.2a), across all sections |
| Type mismatch | error + SkipCurrentNode |
| Missing required key | aggregate error after mapping traversal |
| Exclusive constraint violation | aggregate error after mapping traversal |
| YAML parse failure (including alias resolution failure in adapter/library) | Add a fatal `yaml parse failure` diagnostic and preserve any parser diagnostics already emitted earlier in the same file; AST may be partial or null |
| Duplicate key | error + ignore the later key (first wins) |

---

## 6. Expression Parser Specification

### 6.1 Overview

A recursive descent parser for GitHub Actions `${{ }}` expressions.

### 6.2 Grammar (EBNF)

```
Expression    := LogicalOr
LogicalOr     := LogicalAnd ( "||" LogicalAnd )*
LogicalAnd    := Equality ( "&&" Equality )*
Equality      := Comparison ( ( "==" | "!=" ) Comparison )*
Comparison    := Primary ( ( "<" | "<=" | ">" | ">=" ) Primary )*
Primary       := UnaryExpr
UnaryExpr     := "!" UnaryExpr | Postfix
Postfix       := Atom ( "." Ident | "." "*" | "[" Index "]" | "(" ArgList ")" )*
Atom          := Ident | StringLit | IntLit | FloatLit | "true" | "false" | "null" | "(" Expression ")"
ArgList       := Expression ( "," Expression )*
Index         := Expression
```

**Note**: The GitHub Actions expression specification does not include arithmetic operators (`+`, `-`, `*`, `/`, `%`). actionlint does not parse these either.

### 6.3 Token Types

| Token | Symbol |
|---|---|
| `Ident` | alphanumeric + `_` + `-` |
| `String` | `'...'` (single-quoted, `''` for escape). Double quotes (`"`) are rejected with a diagnostic: "only single quotes are available for string delimiter in expressions". |
| `Int` | integer literal (decimal / `0x` hex) |
| `Float` | floating-point literal |
| `(` `)` `[` `]` `.` `!` | symbols |
| `<` `<=` `>` `>=` `==` `!=` | comparison operators |
| `&&` `\|\|` | logical operators |
| `*` | wildcard (`*` in `foo.*`) |
| `,` | function argument separator |

### 6.4 Expression AST Nodes

| Node Type | Description |
|---|---|
| `VariableNode` | Context variables such as `github`, `env`, `secrets` |
| `ObjectDerefNode` | `foo.bar` — property access |
| `ArrayDerefNode` | `foo.*` — wildcard access |
| `IndexAccessNode` | `foo['bar']` or `foo[0]` — index access |
| `NotOpNode` | `!expr` |
| `CompareOpNode` | `==`, `!=`, `<`, `<=`, `>`, `>=` |
| `LogicalOpNode` | `&&`, `\|\|` |
| `FuncCallNode` | `contains(...)`, `startsWith(...)`, etc. |
| `NullNode` | `null` literal |
| `BoolNode` | `true` / `false` literal |
| `IntNode` | Integer literal |
| `FloatNode` | Floating-point literal |
| `StringNode` | String literal |

### 6.5 Expression Visitor

The expression AST is traversed using the `VisitExprNode(node, parent, entering)` pattern. `entering = true` fires before visiting children; `entering = false` fires after visiting children.

### 6.6 Depth

The parser and the rules walk an expression recursively. A deep expression overflowed the stack, which ends the process without any output: 600 `(` (a 685-byte file), or 940 operands of `||`. An expression error stops this.

| Depth | Message | GitHub |
|---|---|---|
| More than 50 levels | `exceeded max expression depth 50` | Rejects it with the same text (`MaxDepth` in `actions/runner`) |
| More than 100 parentheses, brackets, calls, or `!` around each other | `expression is nested too deeply to check` | Accepts it at 50 levels or fewer |
| A tree of more than 500 levels | `expression is nested too deeply to check` | Rejects it for its length (more than 21,000 characters) |

GitHub counts each node on the longest path from the root to a leaf, the leaf included. It joins a chain of the same `&&` or `||` into one node, and it has no node for parentheses or for the name of a function. The second and third limits are for the stack of Seiton. An expression that GitHub accepts meets them, except one with more than 50 levels of parentheses that GitHub does not count.

- **Long chains**: a chain of `&&` or `||` is valid with thousands of operands. The first 8 operands have one node for each operator, and the rest is a balanced tree, because the value of the operator does not depend on the grouping. A rule must not depend on the grouping of a chain: `fake-ternary` visits the operands of a chain of `||` in order.

---

## 7. Expression Semantic Analysis

> **Ownership boundary note**: This section documents expression semantic analysis that the parser performs. Under the refined boundary (see `Seiton_spec.md` §3), semantic checks are split into two categories:
>
> - **Parser-owned (expression-language intrinsic)**: Function existence, arity/overload matching, operator-local type validity — these do not depend on workflow position or dynamic context. The parser emits diagnostics for these unconditionally.
> - **Linter-owned (GitHub Actions context-dependent)**: Context availability, function availability by workflow position, dynamic property existence, workflow-site-aware type suitability — these depend on the workflow AST and dynamic context resolution. The linter owns these diagnostics via `ExprUndefinedVarRule` and related rules.
>
> The current C# implementation reflects this boundary: the parser emits only expression-language intrinsic diagnostics (§7.1–§7.3), while the linter performs all context-dependent checks using override-aware type inference. Deduplication handles operator-local overlap where both layers may emit equivalent diagnostics.

### 7.1 Built-in Function Signatures

| Function | Parameters | Return | Variadic |
|---|---|---|---|
| `contains` | (string, string) or (array, any) | bool | No |
| `startsWith` | (string, string) | bool | No |
| `endsWith` | (string, string) | bool | No |
| `format` | (string, any...) | string | Yes |
| `join` | (array\|string, string?) | string | No |
| `toJSON` | (any) | string | No |
| `fromJSON` | (string) | any | No |
| `hashFiles` | (string...) | string | Yes |
| `success` | () | bool | No |
| `always` | () | bool | No |
| `failure` | () | bool | No |
| `cancelled` | () | bool | No |
| `case` | (bool, any, any, any...) | any | Yes (trailing args) |

### 7.2 Context Availability Validation

The root identifiers of expressions (`github`, `env`, `vars`, `job`, `steps`, `runner`, `secrets`, `strategy`, `matrix`, `needs`, `inputs`) have different availability depending on the workflow key where the expression appears.

#### 7.2.1 Per-Key Context Availability Table

The complete per-key availability matrix is generated from `data/sources/availability/` and materialized in `Availability.g.cs`. Each workflow key position maps to a dedicated `ExpressionValidationContext` enum value with its own context root array.

Context availability varies by workflow position: workflow-level keys have the fewest roots (3–4), job-level keys progressively gain `strategy`/`matrix`/`needs`/`secrets`, and common step expression sites such as `steps.run`, `steps.with`, and `steps.env` have all 11 roots. See the full table below for the exact per-key matrix; notable exceptions include `steps.if`, which excludes `secrets`, and keys such as `steps.id` / `steps.shell`, which expose no expression roots.

<details>
<summary>Full availability table (reference)</summary>

**Workflow Level:**

| Workflow Key | `github` | `env` | `vars` | `job` | `steps` | `runner` | `secrets` | `strategy` | `matrix` | `needs` | `inputs` |
|---|---|---|---|---|---|---|---|---|---|---|---|
| `run-name` | ✓ | - | ✓ | - | - | - | - | - | - | - | ✓ |
| `env` | ✓ | - | ✓ | - | - | - | ✓ | - | - | - | ✓ |
| `concurrency` | ✓ | - | ✓ | - | - | - | - | - | - | - | ✓ |
| `on.workflow_call.inputs.*.default` | ✓ | - | ✓ | - | - | - | - | - | - | - | ✓ |
| `on.workflow_call.outputs.*.value` | ✓ | - | ✓ | - | - | - | - | - | - | - | ✓ |

> Note: `on.workflow_call.outputs.*.value` additionally has access to `jobs` context (for referencing job outputs).

**Job Level:**

| Workflow Key | `github` | `env` | `vars` | `job` | `steps` | `runner` | `secrets` | `strategy` | `matrix` | `needs` | `inputs` |
|---|---|---|---|---|---|---|---|---|---|---|---|
| `jobs.<id>.if` | ✓ | - | ✓ | - | - | - | - | - | - | ✓ | ✓ |
| `jobs.<id>.name` | ✓ | - | ✓ | - | - | - | - | ✓ | ✓ | ✓ | ✓ |
| `jobs.<id>.runs-on` | ✓ | - | ✓ | - | - | - | - | ✓ | ✓ | ✓ | ✓ |
| `jobs.<id>.env` | ✓ | - | ✓ | - | - | - | ✓ | ✓ | ✓ | ✓ | ✓ |
| `jobs.<id>.concurrency` | ✓ | - | ✓ | - | - | - | - | ✓ | ✓ | ✓ | ✓ |
| `jobs.<id>.strategy` | ✓ | - | ✓ | - | - | - | - | - | - | ✓ | ✓ |
| `jobs.<id>.continue-on-error` | ✓ | - | ✓ | - | - | - | - | ✓ | ✓ | ✓ | ✓ |
| `jobs.<id>.timeout-minutes` | ✓ | - | ✓ | - | - | - | - | ✓ | ✓ | ✓ | ✓ |
| `jobs.<id>.environment` | ✓ | - | ✓ | - | - | - | - | ✓ | ✓ | ✓ | ✓ |
| `jobs.<id>.environment.url` | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | - | ✓ | ✓ | ✓ | ✓ |
| `jobs.<id>.outputs.<out_id>` | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| `jobs.<id>.with.<with_id>` | ✓ | - | ✓ | - | - | - | - | ✓ | ✓ | ✓ | ✓ |
| `jobs.<id>.secrets.<secret_id>` | ✓ | - | ✓ | - | - | - | ✓ | ✓ | ✓ | ✓ | ✓ |
| `jobs.<id>.defaults.run` | ✓ | ✓ | ✓ | - | - | - | - | ✓ | ✓ | ✓ | ✓ |
| `jobs.<id>.container` | ✓ | - | ✓ | - | - | - | - | ✓ | ✓ | ✓ | ✓ |
| `jobs.<id>.container.image` | ✓ | - | ✓ | - | - | - | - | ✓ | ✓ | ✓ | ✓ |
| `jobs.<id>.container.credentials` | ✓ | ✓ | ✓ | - | - | - | ✓ | ✓ | ✓ | ✓ | ✓ |
| `jobs.<id>.container.env.<env_id>` | ✓ | ✓ | ✓ | ✓ | - | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| `jobs.<id>.services` | ✓ | - | ✓ | - | - | - | - | ✓ | ✓ | ✓ | ✓ |
| `jobs.<id>.services.<sid>.credentials` | ✓ | ✓ | ✓ | - | - | - | ✓ | ✓ | ✓ | ✓ | ✓ |
| `jobs.<id>.services.<sid>.env.<eid>` | ✓ | ✓ | ✓ | ✓ | - | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |

**Step Level:**

| Workflow Key | `github` | `env` | `vars` | `job` | `steps` | `runner` | `secrets` | `strategy` | `matrix` | `needs` | `inputs` |
|---|---|---|---|---|---|---|---|---|---|---|---|
| `jobs.<id>.steps.if` | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | - | ✓ | ✓ | ✓ | ✓ |
| `jobs.<id>.steps.name` | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| `jobs.<id>.steps.run` | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| `jobs.<id>.steps.with` | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| `jobs.<id>.steps.env` | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| `jobs.<id>.steps.continue-on-error` | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| `jobs.<id>.steps.timeout-minutes` | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| `jobs.<id>.steps.working-directory` | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |

</details>

#### 7.2.2 Function Availability by Context

| Function | Availability |
|---|---|
| `hashFiles()` | Step-level keys only (all `jobs.<id>.steps.*` positions) |
| `success()` / `failure()` / `cancelled()` / `always()` | `if:` conditions only (`jobs.<id>.if` and `jobs.<id>.steps.if`) |

#### 7.2.3 Key Observations

- **`jobs.<id>.if`** uses the most restricted set (4 roots: github, vars, needs, inputs) because it is evaluated before strategy/matrix expansion.
- **`jobs.<id>.strategy`** shares the same restricted set as `jobs.<id>.if` (4 roots).
- **`jobs.<id>.env`** is the only job-level mapping key that permits `secrets`.
- **`jobs.<id>.steps.if`** is the only step-level key that excludes `secrets` (10 roots vs 11 for other step keys).
- **`jobs.<id>.environment.url`** and **`jobs.<id>.outputs.<out_id>`** have broader access than most job-level keys because they are evaluated after step execution.
- **Container/service env** keys gain `job`, `runner`, `env` contexts compared to regular job-level keys.
- **Container/service credentials** keys gain `env` and `secrets` compared to regular job-level keys.

### 7.3 Type Validation

Expression type system:
- `AnyType` / `NullType` / `BoolType` / `NumberType` / `StringType`
- `ObjectType` (properties map) / `ArrayType` (element type)
- `EmptyObjectType` / `EmptyArrayType`

Type inference is performed bottom-up while traversing the expression.

### 7.4 Operator Type Validation

The following operator usages are treated as errors when type information is available:

- **Comparison operators** (`<`, `>`, `<=`, `>=`): operands must not be `null`, `bool`, `array`, or `object` type.
- **Logical NOT** (`!`): operand must not be `array` or `object` type.
- **Wildcard access** (`.*`): receiver must be `array`, `object`, or `any`; any other type is an error.
- **Index access** (`[]`): if receiver is `array`, index must be `number` or `string`; if receiver is `object`, index must be `string`.
  - GitHub converts a string index of an array to a number, so `array[inputs.n]` works when the value is `"1"`. The result has the type of the element, as for a number index.
  - A string literal that gives no index is an error, because the result is always `null`. The conversion follows `ExpressionUtility.ParseNumber` and `Index` of `actions/runner`: surrounding spaces are ignored, an empty string is 0, `0x` and `0o` are accepted in lowercase only, and a fraction is rounded down. `'1'`, `''`, `'0x1'`, and `'1.5'` are valid. `'key'`, `'-1'`, `'0X1'`, `'NaN'`, and `'Infinity'` are errors.
  - The result of an object filter (`x.*`) stays a filter through each following access, and each access applies to each element. So `x.*.meta['key']` equals `x.*.meta.key`, and every string is a valid index.
  - This is an intentional divergence from actionlint, which reports every string index of an array. Checked with runs on GitHub on [2026-12-21](https://github.com/guitarrapc/setup-seiton/actions/runs/50889457151) and [2026-12-22](https://github.com/guitarrapc/setup-seiton/actions/runs/50942402574).

When either operand resolves to `any`, no error is emitted (insufficient type information).

#### 7.4.1 Two-Pass Operator Validation

Operator type validation runs at two distinct stages:

1. **Parser pass** (§7.4 rules above): Uses static type inference from the expression AST alone. Dynamic context roots (`matrix`, `inputs`, `steps`, `needs`) resolve to `any` at this stage. The `any` guard above applies — no errors are emitted when either operand is `any`.

2. **Lint pass** (via `ExprUndefinedVarRule`): Re-runs the same operator type checks with override-aware type inference, where dynamic context roots are resolved from AST-level definitions (§7.5). This can detect type errors that the parser pass cannot (e.g., `bool <= matrix.a` where `matrix.a` is `array<bool>`). In the current implementation, the lint pass does **not** fully mirror the parser's `any` guard: it may still emit a comparison diagnostic when only one operand remains `any`, and suppresses ordering diagnostics only when both operands are `any`.

The two passes validate the same operator categories, but they do not currently apply the `any` guard identically. The lint pass replaces any parser diagnostic that has an identical message and line (dedup by `severity + message + line`). When the lint pass infers more specific types, its diagnostic message will differ from the parser's (e.g., `array<bool>` vs `any`), so both survive if the parser erroneously emitted. The parser-pass `any` guard minimizes this duplication by ensuring the parser stays silent when type information is incomplete, but the lint pass may still report an error when only one operand remains `any`.

### 7.5 Dynamic Context Resolution

The `steps`, `matrix`, `needs`, and `inputs` context roots are dynamic: their property keys are determined from the AST at lint time rather than from a static schema.

- `steps.<id>`: resolved from step `id:` values within the job. Each known step ID exposes `outcome`, `conclusion`, and `outputs.<key>`.
- `matrix.<key>`: resolved from `strategy.matrix:` keys within the job.
- `needs.<job_id>`: resolved from the job's `needs:` list and the referenced job's `outputs:` section.
- `inputs.<name>`: resolved from `on.workflow_call.inputs:` or `on.workflow_dispatch.inputs:` definitions.

The type of `inputs.<name>` depends on the event, as the GitHub Docs define for the `inputs` context (DP-GITHUB-TRUTH). Runs on GitHub on 2026-12-21 gave the same types ([`workflow_dispatch`](https://github.com/guitarrapc/setup-seiton/actions/runs/50889033030), [`workflow_call`](https://github.com/guitarrapc/setup-seiton/actions/runs/50888972108)):

| Declared `type` | `workflow_call` | `workflow_dispatch` |
|---|---|---|
| `boolean` | `bool` | `bool` |
| `number` | `number` | `string` |
| `string` | `string` | `string` |
| `choice`, `environment` | - | `string` |

So `fromJSON(inputs.n)` is valid for a `workflow_dispatch` input declared as `number`, and is reported for a `workflow_call` input declared as `number`, although GitHub converts the number and evaluates it. In `github.event.inputs`, every `workflow_dispatch` input is a `string`. This is an intentional divergence from actionlint, which types a `workflow_dispatch` input declared as `number` as `number`.

**Still open**: when a workflow declares inputs for both events, the types come only from the event that is written first.

When a known set of keys exists, the context type is a strict object and unknown property access is an error. When no key information is statically available, the context type is a loose object and unknown property access is not reported.

### 7.6 Status Check Function Restriction

The functions `success()`, `failure()`, `cancelled()`, and `always()` are only valid in `if:` conditions (job-level `if:` and step-level `if:`). Using them in other expression positions (e.g., `env:` values, `with:` inputs) is an error.

### 7.7 `vars` Naming Convention

Property names accessed via `vars.<name>` must conform to the following rules:

- Must not start with `GITHUB_` (case-insensitive).
- Must match the pattern `[a-zA-Z_][a-zA-Z0-9_]*`.

Violations are reported as errors.

---

## 8. Parser/Linter Boundary

### 8.1 Parser-Owned Contract

The parser contract in this document includes:

- YAML event interpretation
- AST node construction
- Parser diagnostics
- Expression syntax parsing and AST construction
- Expression-language intrinsic validation:
  - Built-in function existence (unknown function detection)
  - Function arity and overload matching
  - Operator-local type validity (comparison, logical-not, wildcard, index)
  - `vars` naming convention

### 8.2 Linter-Owned Contract

The following are intentionally outside this document and are specified in `Seiton_Linter_spec.md`.

- Rule/pass callback interfaces
- Rule traversal order
- Rule configuration and final diagnostic filtering
- GitHub Actions context-dependent expression validation:
  - Context availability by workflow position
  - Function availability by workflow position (e.g., `hashFiles` step-only, status functions `if`-only)
  - Dynamic property existence and strictness (matrix, steps, needs, inputs)
  - Workflow-site-aware type suitability

> **Implementation note**: Context-dependent expression checks are performed exclusively by the linter's `ExprUndefinedVarRule`. The parser emits only expression-language intrinsic diagnostics. Operator-local type checks (compare, index, member-access type) may overlap between parser and linter; deduplication eliminates duplicates in the final output.

### 8.3 Integration Contract

Integration between parser and linter is fixed as follows.

- Linter consumes `ParseResult` from parser as its sole structural input.
- Parser remains reusable without rule execution.
- Rule-originated diagnostics may set `RuleId`; parser-originated diagnostics do not require `RuleId`.
- Parser output reserves an optional expression-artifact hook (occurrence metadata, expression AST, site information) that the linter and custom rules can consume without re-parsing expressions when present. When the hook is absent, downstream consumers fall back to their existing expression parse caches.

Detailed linter runtime behavior is defined in `Seiton_Linter_spec.md`.

---

## 9. Generated Data Specification

Generated data pipeline specification has been moved to `Seiton_Update_spec.md`.

This section remains as a boundary marker so the §0–§11 outline stays consistent across language companion documents.

Key parser-relevant contract points (see `Seiton_Update_spec.md` for full details):

- Generated data is produced by `Seiton.Update`, a maintainer-only CLI tool.
- Parser and rules do not make network requests at runtime; all generated data is compile-time constant.
- Official GitHub sources are normative; actionlint data is used for differential validation only.

---

## 10. Diagnostic Specification

### 10.1 Diagnostic Structure

| Field | Type | Description |
|---|---|---|
| Severity | enum | Info / Warning / Error |
| Message | string | Human-readable error message |
| Location | TextRange | Source position |
| RuleId | string? | Applicable rule ID (for rule-originated diagnostics) |
| RelatedLocations | TextRange[]? | Related positions (e.g., opposing side of exclusive constraint) |
| Help | string? | Fix suggestion |
| FilePath | string? | Source file path propagated from Parse/Lint entrypoint |
| Fix | DiagnosticFix? | Auto-fix data (description + text edits). See Linter spec §8.1 for structure |
| Metadata | map[string,string]? | Rule-specific key-value metadata |

### 10.2 Location Policy

| Situation | Primary location |
|---|---|
| Unknown key | Key position |
| Type mismatch | Value position |
| Missing required key | Section start position |
| Exclusive constraint violation | Position of the causative key |
| Duplicate key | Position of the 2nd key |
| Expression error | Offset within expression mapped to source position |

### 10.3 Message Format Convention

Diagnostic messages follow these principles so that users can immediately identify **where** and **what** went wrong.

#### Principle 1: Messages include section context

Every message must convey "where (section/field) + what (problem)" in one line. Generic messages that lack location context (e.g., bare `string should not be empty`) are prohibited.

| Bad | Good |
|---|---|
| `string should not be empty` | `"runs-on" label should not be empty` |
| `string should not be empty` | `"container" image should not be empty` |

#### Principle 2: Use section.field path for nested contexts

For values inside a named section, use dotted path or quoted section name + description:

- `on.workflow_call input "foo" is missing "type"`
- `"container" ports element should not be empty`

#### Principle 3: Missing-key messages use subject-first word order

When a required key is missing, the section/subject comes first so users immediately know where to look:

| Bad | Good |
|---|---|
| `group name is missing in "concurrency" section` | `"concurrency" section is missing group name` |
| `"type" is missing at "foo" input of workflow_call event` | `on.workflow_call input "foo" is missing "type"` |

#### Principle 4: `on` sub-sections include `on.` path prefix

Events parsed under `on:` must use `on.{eventName}` as the section path:

- `on.workflow_call input "foo" is missing "type"`
- `on.workflow_call output "bar" is missing "value"`

#### Principle 5: Diagnostic messages use dotted-path format for job and step context

Job and step diagnostics use a dotted-path prefix aligned with GitHub Actions workflow syntax (e.g., `jobs.'build'.steps[1]`), so the user immediately knows which job/step/property is affected. When the job ID is unavailable (e.g., action metadata), the prefix falls back to `steps[{stepIndex}]`.

#### Principle 6: Unexpected-key messages use dotted-path prefix for location context

Format: `{locationPath} has unexpected key "{key}" for {sectionDescription}. expected one of ...`

Where `{sectionDescription}` is either:
- `"{sectionType}" section` for named mapping sections (e.g., `"job" section`, `"concurrency" section`)
- A descriptive phrase that identifies the step execution type (e.g., `step to execute action`, `step to run shell command`)

When there is no location context (workflow-level), the prefix is omitted.

#### Principle 6a: Prefix scope — when location prefixes are NOT added

Prefixes are added only when **multiple instances** of the same section type can coexist (jobs, steps). Structurally unique scopes (workflow root, workflow-level defaults/concurrency, event-level) do not receive a prefix.

Exception: `on.workflow_dispatch.inputs` and `on.workflow_call.secrets` receive prefixes because `for "inputs"` / `for "secrets"` alone is ambiguous across events.

<details>
<summary>Dotted-path message examples (Principles 5–6a)</summary>

**Job-level examples (Principle 5):**
- `jobs.'build'.name must be string`
- `jobs.'deploy'.strategy.max-parallel must be integer`
- `jobs.'test' cannot have both uses and steps`
- `"runs-on" section is missing in jobs.'build'`

**Step-level examples (Principle 5):**
- `jobs.'build'.steps[1] has unexpected key "shell" for step to execute action. expected one of ...`
- `jobs.'deploy'.steps[3] must run script with "run" section or run action with "uses" section`
- `jobs.'build'.steps[1] key "env" is duplicated in step. previously defined at line:12,col:9`

**Job-scope unexpected-key (Principle 6):**
- `jobs.'build' has unexpected key "X" for "job" section`
- `jobs.'deploy'.concurrency has unexpected key "X" for "concurrency" section`
- `jobs.'build'.container.credentials has unexpected key "X" for "credentials" section`
- `jobs.'build'.services.'redis' has unexpected key "X" for "services" section`

**Shared helpers** — prefix only at job level:
- `unexpected key "X" for "concurrency" section` (workflow-level, no prefix)
- `jobs.'deploy'.concurrency has unexpected key "X" for "concurrency" section` (job-level)

**Event-scope:**
- `on.workflow_dispatch.inputs has unexpected key "X" for "inputs" section`

**Prefix scope table (Principle 6a):**

| Scope | Prefix added? | Reason |
|---|---|---|
| Workflow root | No | Only one per file |
| Workflow-level `defaults`, `concurrency` | No | Only one instance of each |
| Event-level | No (*) | Each event name is unique under `on:` |
| Job-level sections | **Yes** | Multiple jobs can define same section |
| Step-level | **Yes** | Multiple steps exist per job |

This is an intentional divergence from actionlint. In compatibility tests, these messages are classified as `LINE_MATCH` (same line, different text).

</details>

#### Normative empty-value message table

These replace the former generic `"string should not be empty"` message:

| Context | Message |
|---|---|
| `runs-on` scalar / label element | `"runs-on" label should not be empty` |
| `runs-on.group` | `"runs-on" group should not be empty` |
| `runs-on.labels` element | `"runs-on" label should not be empty` |
| `container` scalar image | `"container" image should not be empty` |
| `container.image` mapping key | `"container" image should not be empty` |
| `container.ports` element | `"container" ports element should not be empty` |
| `container.volumes` element | `"container" volumes element should not be empty` |
| `services.{name}` image | `"{name}" service image should not be empty` |
| step `id` | `step id should not be empty` |
| webhook filter element | `"{filterName}" filter value should not be empty` |
| `workflow_call` output value | `on.workflow_call output "{name}" value should not be empty` |
| glob pattern (linter) | `glob pattern should not be empty` |
| job ID (linter) | `job ID should not be empty` |
| step ID (linter) | `step ID should not be empty` |
| `snapshot.version` | `"snapshot" version should not be empty` |

#### Normative missing-key message table

| Context | Message |
|---|---|
| `workflow_call` input missing type | `on.workflow_call input "{name}" is missing "type"` |
| `workflow_call` output missing value | `on.workflow_call output "{name}" is missing "value"` |
| `concurrency` missing group | `"concurrency" section is missing group name` |

---

## 11. Allowed Keys

Below is the complete list of allowed keys for each mapping section. All unknown keys produce a diagnostic error.

### 11.1 Workflow Top-Level

```
name, run-name, on, permissions, env, defaults, concurrency, cache-mode, jobs
```

### 11.2 Job

```
name, needs, runs-on, permissions, environment, concurrency, outputs,
env, defaults, if, steps, timeout-minutes, strategy, continue-on-error,
container, services, uses, with, secrets, snapshot, cache-mode
```

### 11.3 Step

```
id, if, name, uses, run, with, env, shell, working-directory,
continue-on-error, timeout-minutes
```

### 11.4 Strategy

```
matrix, fail-fast, max-parallel
```

### 11.5 Defaults

```
run
```

### 11.6 defaults.run

```
shell, working-directory
```

### 11.7 Concurrency

```
group, cancel-in-progress, queue
```

### 11.8 Container

```
image, credentials, env, ports, volumes, options
```

### 11.9 Credentials

```
username, password
```

### 11.10 Environment

```
name, url, deployment
```

### 11.11 runs-on (mapping form)

```
labels, group
```

### 11.12 workflow_dispatch

```
inputs
```

### 11.13 workflow_dispatch input

```
description, required, default, type, options
```

### 11.14 workflow_call

```
inputs, secrets, outputs
```

### 11.15 workflow_call input

```
description, required, default, type
```

### 11.16 workflow_call secret

```
description, required
```

### 11.17 workflow_call output

```
description, value
```

### 11.18 repository_dispatch

```
types
```

### 11.19 schedule entry

```
cron, timezone
```

### 11.20 Webhook event options

Allowed options per event are defined in the event spec table. Common candidates:
```
types, branches, branches-ignore, tags, tags-ignore,
paths, paths-ignore, workflows, inputs, secrets, outputs
```

---

## 12. Mutual Constraints and Conditional Requirements

| Section | Constraint |
|---|---|
| Workflow | `on` required, `jobs` required |
| Job (normal) | `steps` required, `runs-on` required |
| Job (reusable) | `uses` required; `steps` / `runs-on` / `environment` / `outputs` / `env` / `defaults` / `timeout-minutes` / `continue-on-error` / `container` are forbidden |
| Job | `uses` and `steps` are mutually exclusive |
| Job | `with` / `secrets` allowed only when `uses` is present |
| Step | `run` and `uses` are mutually exclusive; one is required |
| Webhook event | `branches` and `branches-ignore` are mutually exclusive |
| Webhook event | `tags` and `tags-ignore` are mutually exclusive |
| Webhook event | `paths` and `paths-ignore` are mutually exclusive |
| Concurrency | `group` is required |
| Concurrency | `queue: max` and `cancel-in-progress: true` are mutually exclusive (literals only) |
| Container | `image` is required |
| Credentials | Both `username` and `password` are required |
| Environment | `name` is required |
| workflow_call input | `type` is required |
| workflow_call output | `value` is required |
| Defaults | `run` is required |
| max-parallel | > 0 |
| timeout-minutes | > 0. A step value also gets a warning for a fraction and for a value above 360 (§3.12) |
| schedule | `cron` is required |

---

## 13. Case Sensitivity Rules

| Section | Key comparison | Notes |
|---|---|---|
| Workflow top-level keys | case-sensitive | |
| Job ID | case-insensitive | duplicate detection |
| Job internal keys | case-sensitive | |
| Step internal keys | case-sensitive | |
| Matrix row name | case-insensitive | |
| Env variable name | case-insensitive | |
| Permission scope | case-insensitive | |
| workflow_dispatch input name | case-insensitive | |
| with input name | case-insensitive | |
| Event name | case-sensitive | |

---

## 14. YAML Polymorphic Field Handling

> Quick-reference summary. The normative parse algorithms are defined in §3. This table provides a consolidated view of all polymorphic fields.

| Field | Possible forms | Parse strategy |
|---|---|---|
| `on:` | scalar / sequence / mapping | 3-way branch |
| `runs-on:` | scalar / sequence / mapping / expression | 4-way branch |
| `permissions:` | scalar / mapping | 2-way branch |
| `env:` | expression / mapping | 2-way branch |
| `container:` | scalar (image name) / mapping | 2-way branch |
| `services:` | expression / mapping | 2-way branch |
| `credentials:` | expression / mapping | 2-way branch |
| `concurrency:` | scalar (group name) / mapping | 2-way branch |
| `environment:` | scalar (name) / mapping | 2-way branch |
| `needs:` | scalar / sequence | stringOrStringSequence |
| `secrets:` (job level) | `"inherit"` / mapping | 2-way branch |
| `matrix:` | expression / mapping | 2-way branch |
| `matrix.include` / `matrix.exclude` | expression / sequence | elements are further expression / mapping |
| `matrix.<row>` | expression / sequence | |
| Bool / Int / Float | expression / literal | parseBool / parseInt / parseFloat |
