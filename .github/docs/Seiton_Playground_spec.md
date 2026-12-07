# Seiton Playground Specification

> This document is WASM-language-neutral — it specifies WHAT the Playground does, not HOW a specific language implementation achieves it. Defines the playground functional contract: architecture, WASM interop API, UI behavior, deployment, and operational constraints. For language-specific implementation details, see `Seiton_Playground_csharp_spec.md` or `Seiton_Playground_go_spec.md`.

> **Cross-document rule**: This spec is the source of truth for playground behavior. When revised, also review and update `Seiton_Playground_csharp_spec.md` and `Seiton_Playground_go_spec.md` for consistency.

---

## 1. Scope and Motivation

### 1.1 Purpose

Provide a browser-based playground that runs Seiton's lint engine entirely in-browser via WebAssembly. User YAML input is never transmitted to a server.

### 1.2 Reference

The [actionlint playground](https://github.com/rhysd/actionlint/tree/main/playground) serves as reference architecture (Go→WASM, CodeMirror editor, static deployment).

### 1.3 Constraints

- No server-side processing — all lint execution happens in WASM on the client
- Static hosting only (GitHub Pages)
- Network-dependent lint rules (e.g., digest pinning, online audit) are disabled in the playground

---

## 2. Architecture

### 2.1 Layer Diagram

```
┌────────────────────────────────────────────────┐
│  Lint Engine (compiled to WASM)                │
├────────────────────────────────────────────────┤
│  WASM Interop Layer                            │
│  Exports: RunLint / ApplyAllFixes / GetProductVersion │
├────────────────────────────────────────────────┤
│  WASM Runtime Glue (language-specific)         │
├────────────────────────────────────────────────┤
│  main.js + CodeMirror UI                       │
├────────────────────────────────────────────────┤
│  GitHub Pages (static hosting)                 │
└────────────────────────────────────────────────┘
```

### 2.2 Processing Flow

1. Browser loads `index.html`
2. `main.js` initializes the WASM runtime
3. JS obtains references to exported WASM functions
4. User edits YAML in CodeMirror editor
5. After debounce (500ms), JS calls `RunLint(yamlSource, filePath)` for the Result tab, `RunLintWithFlowJson` for the Flow tab, or `RunLintWithMermaid` for the Mermaid tab.
6. WASM side: one parse + lint execution; Flow/Mermaid data is materialized only for its active tab.
7. WASM returns diagnostic results as UTF-8 JSON
8. JS renders results table + gutter markers in the editor

### 2.3 WASM Interop API

Exported functions callable from JavaScript:

| Function | Parameters | Return | Description |
|---|---|---|---|
| `RunLint` | `(yamlSource: string, filePath: string)` | UTF-8 JSON byte array | Diagnostic result array |
| `RunLintWithFlowJson` | `(yamlSource: string, filePath: string)` | UTF-8 JSON byte array | `{"diagnostics":[...],"flow":flow-json}` from one parse |
| `RunLintWithMermaid` | `(yamlSource: string, filePath: string)` | UTF-8 JSON byte array | `{"diagnostics":[...],"mermaid":"flowchart …"}` from one parse |
| `ApplyAllFixes` | `(yamlSource: string, filePath: string)` | `string` | Fixed YAML (original text on error) |
| `ApplyAllFixesWithNetworkAsync` | `(yamlSource: string, filePath: string)` | `Promise<string>` | JSON: `{"yaml":"...","resolved":N,"skipped":N,"failed":N}` |
| `SetConfig` | `(configYaml: string)` | UTF-8 JSON byte array | Config diagnostic array (empty = success) |
| `SetLockfile` | `(lockfileYaml: string)` | UTF-8 JSON byte array | Lockfile diagnostic array (empty = usable or no lockfile) |
| `GetFlowJson` | `(yamlSource: string, filePath: string)` | UTF-8 JSON byte array | flow-json document for the Flow tab (see §2.7) |
| `GetProductVersion` | none | `string` | Build version string |

#### 2.3.1 SetConfig Behavior

- Parses `configYaml` as a seiton configuration (same format as `.github/seiton.yaml`)
- On success: stores the parsed `LintConfig` for subsequent `RunLint`/`ApplyAllFixes` calls; returns empty JSON array `[]`
- On parse/validation errors: returns diagnostic array (same schema as `RunLint`); previous valid config is retained
- Empty or whitespace-only input: resets to default config (no overrides)
- Uses content-hash caching to skip re-parse when config content has not meaningfully changed (see §3.4)
- Keeps the lockfile of `SetLockfile`, also when the config is invalid

#### 2.3.2 SetLockfile Behavior

- Takes the text of `.github/workflows/actions.lock` from the Lockfile tab. Every later lint, flow, and fix call uses it as the lockfile of the repository, with the file selector path as the repository-relative path (`Seiton_Linter_spec.md` §4.5.4). The Playground never reads a lockfile from anywhere else.
- **WHY**: without it, the Playground reported `unpinned-uses` for a step that a lockfile covers, and a network fix pinned that step, although the CLI does neither.
- Empty or whitespace-only input: no lockfile, the default. Lint is as without repository context, so it does not suggest `gh actions-lock`. **WHY**: a user who never opened the tab should not get advice about a file that the Playground cannot have.
- A lockfile that cannot be used is still set, so lint reports the reason on each step as it does for the file on disk. The return value is one entry, `{"message":".github/workflows/actions.lock cannot be used: <reason>"}`, which the tab shows under its editor.
- Keeps the config of `SetConfig`.
- Uses content-hash caching without normalization (see §3.4.5).

### 2.4 Diagnostic JSON Schema

```json
[
  {
    "message": "Diagnostic message text",
    "line": 5,
    "column": 3,
    "severity": "Error | Warning | Info",
    "ruleId": "rule-name | null",
    "fixable": true,
    "fixDescription": "Fix description | null"
  }
]
```

Non-functional requirement:

- Diagnostic completeness is mandatory on every `RunLint` path (workflow and action metadata). Any non-empty diagnostic in the returned JSON must preserve meaningful fields (`line >= 1`, `column >= 1`, non-empty `message`, and valid `severity`) in both the payload and rendered UI.

### 2.5 Input Normalization

- `yamlSource`: null/empty treated as empty string
- `filePath`: null/whitespace trimmed; defaults to `.github/workflows/test.yml` when absent

### 2.6 Error Handling Contract

- WASM exported functions must never propagate unhandled exceptions across the interop boundary. An unhandled exception causes the WASM runtime to abort irreversibly.
- `RunLint`: on internal error, returns a single-element diagnostic array with `ruleId: "internal-error"`, message prefixed with `[internal error]`, position `(1,1)`, severity `Error`, `fixable: false`.
- `ApplyAllFixes`: on error, logs to browser console and returns the original input text unchanged.
- `SetConfig`: on internal error, returns single-element diagnostic array (same as `RunLint` error format); previous valid config is retained.
- `SetLockfile`: on internal error, returns single-element diagnostic array (same as `RunLint` error format).
- `GetFlowJson`: on internal error, returns an empty flow document with an `error` property (`{"version":1,"workflows":[],"error":"..."}`) so the flow-json shape never breaks the UI parser.
- `GetProductVersion`: on error, returns `"unknown"`.

### 2.7 Flow API

`GetFlowJson` returns the **flow-json contract** — the same machine-readable workflow-structure document as `seiton check --format flow-json` (see `Seiton_CLI_spec.md` §6.6). It remains available as an independent API for explicit Flow requests. The interactive Flow tab instead calls `RunLintWithFlowJson`, so diagnostics and flow come from one parse. Likewise, the Mermaid tab calls `RunLintWithMermaid`.

- **WHY shared contract**: parsing YAML separately in the UI would create interpretation drift between lint and visualization. Both CLI and Playground derive the same Seiton.Core flow contract from the parsed AST; the memory-constrained Playground serializes the live UTF-8 AST directly so it does not need an additional owned flow object graph.
- Non-workflow documents (e.g. `action.yml`) yield an empty `workflows` array; the Flow tab shows an empty-state notice.
- The Flow-only API caches by YAML content hash and path. Interactive tab calls do not issue a second Flow interop request after linting.
- The UI records its flow staleness key only after a non-error response can be rendered; backend errors and unavailable graph dependencies remain retryable without editing the YAML.
- Intermediate YAML is passed to the WASM parser; Flow renders the parser's current partial/error result rather than retaining stale workflow structure.

---

## 3. Lint Execution Behavior

### 3.1 Debounce and Re-entry Control

| Behavior | Specification |
|---|---|
| Debounce interval | 500ms after last `change` event |
| Paste bypass | Lint executes immediately on paste (no debounce) |
| Re-entry guard | `lintInProgress` flag prevents concurrent lint invocations |
| Pending retry | If content changes during lint execution, a debounced re-lint is scheduled after completion |
| Staleness check | Lint is skipped when `(source, filePath, configVersion)` triple is identical to the last successful lint; `configVersion` covers the config and the lockfile |
| Intermediate YAML | Every debounced editor state is linted, including incomplete mapping keys and values; the UI does not maintain syntax-specific defer rules |
| Staleness non-update | Internal-error results do not update the staleness cache (allows retry on next keystroke) |
| Staleness invalidation | File-type change, fix application, URL fetch, and config or lockfile change clear the staleness cache |

### 3.2 Runtime Death Detection

When the WASM runtime crashes (exits with non-zero code):

1. Set `runtimeAlive = false`
2. Stop all subsequent lint/fix calls
3. Display persistent error toast (60s duration) + insert inline error row into results table prompting page reload

Detection pattern: catch errors matching `"runtime already exited"` from WASM interop calls.

### 3.3 Apply All Fixes

- Calls `ApplyAllFixesWithNetworkAsync(source, filePath)` via WASM export
- If returned YAML differs from input: update editor, invalidate staleness, re-lint
- If unchanged: show informational toast (no fix was applicable or an error occurred)
- Network-dependent fixes (pinning via GitHub API, image digest resolution via OCI registries) require `enable-network` in the config; when enabled, resolves SHAs and digests concurrently before applying fixes
- Uses the currently active config (last successful `SetConfig` result) and the lockfile of the last `SetLockfile` call; a network fix does not pin a step that the lockfile covers
- Real-time analysis omits the browser structural-hint pre-pass for incomplete-input safety; this explicit operation uses the full fix-capable parse path on the editor snapshot

### 3.4 Config Content-Hash Caching

`LintConfigYamlParser.Parse()` allocates internally (VYaml reader, dictionaries, lists). Re-parsing on every lint call would add unnecessary GC pressure on the constrained WASM heap. The WASM side caches the parsed config and only re-parses when meaningful content changes.

#### 3.4.1 Normalization Before Hashing

Before computing the content hash, the config YAML string is normalized:

1. Split into lines
2. Strip trailing whitespace from each line
3. Remove lines that are empty after stripping (blank lines)
4. Join remaining lines with `\n`

This ensures cosmetic edits (adding/removing blank lines, trailing spaces) do not trigger re-parse.

#### 3.4.2 Hash and Cache Strategy

| Step | Action |
|---|---|
| 1 | Normalize the incoming `configYaml` string |
| 2 | Compute XxHash64 of the normalized UTF-8 bytes |
| 3 | Compare hash to the previously cached hash |
| 4a | Hash matches → return cached diagnostics (skip parse entirely) |
| 4b | Hash differs → parse via `LintConfigLibrary.Validate()`, store new hash + parsed config + diagnostics |

#### 3.4.3 Cache Invalidation

- The config cache has exactly one slot (single-document playground)
- Empty/whitespace-only input resets to default config and clears the cache slot
- The cached config is retained across lint calls until explicitly changed via `SetConfig`

#### 3.4.4 Interaction with Lint Staleness

- JS side tracks a `configVersion` counter (incremented on each successful `SetConfig` and on each `SetLockfile`, whose result changes lint whether the lockfile is usable or not)
- When config or lockfile changes: the new `configVersion` makes the staleness triple differ, and JS triggers re-lint
- The staleness triple becomes `(source, filePath, configVersion)` — any component change triggers re-lint

#### 3.4.5 Lockfile Content-Hash Caching

- `SetLockfile` hashes the UTF-8 text with XxHash64 and parses only when the hash changes. The text is not normalized: the lockfile checks reject some white space, such as a tab or a lone CR, that normalization would hide.
- One slot, as for the config. Empty or whitespace-only input clears it.
- A change drops the lint output cache. The network resolver caches stay, because they do not depend on the lockfile.

---

## 4. UI Specification

### 4.1 Feature Catalog

| Feature | Description |
|---|---|
| YAML editor | CodeMirror 5 with yaml mode, auto-grow (`viewportMargin: Infinity`), line numbers, active line highlight |
| Config and lockfile editors | Collapsible panel below YAML editor with Config and Lockfile tabs (`role="tablist"`), each a CodeMirror 5 editor with yaml mode and its own template select; edits debounced 500ms before `SetConfig` / `SetLockfile` call; the reason a tab's content cannot be used shows under its editor, and the tab gets a red dot so it is visible from the other tab and while collapsed. Lockfile templates lock the default sample's actions for `test.yml` (real commits and IDs), or lock another workflow only. |
| Real-time lint | Debounce 500ms, immediate on paste, staleness check |
| Results table | Position chip + severity chip (Error/Warning/Info color-coded) + message + ruleId chip + fixable chip per diagnostic; left-border tint by severity (`data-severity` attribute). Long messages that overflow 3 lines when rendered show a link-style **Show more** / **Show less** control (toggle does not trigger row jump; omitted when line-clamp would not hide text) |
| Gutter markers | Error = red (`--danger`), Warning = yellow (`--warning`), Info = blue (`--info`), CSS class-based |
| Row click jump | Clicking a diagnostic row moves editor cursor to that position |
| Loading indicator | "Loading WebAssembly binary..." shown until WASM runtime is ready |
| File type selector | `workflow` (`.github/workflows/test.yml`) / `action.yml` |
| Sample selector | Built-in YAML snippets: default, simple, minimal, fixPermissions, matrix, parallelSteps, lockfile, actionComposite. `actionComposite` auto-switches file type to `action.yml`; others switch to workflow. Each sample is a workflow and its lockfile: `lockfile` also loads its `.github/workflows/actions.lock` (the `onboarded` template, which locks every step; a step that a lockfile does not cover has no fix, because only `gh actions-lock` can add its entry, so a sample with one would show a warning that the Playground cannot fix) into the Lockfile tab, applies it without the edit debounce, and shows that tab; every other sample clears the Lockfile tab, so it lints as on a fresh load. Samples use action versions that `outdated-action-runner` does not report, so their diagnostics show the intended problems only. |
| Permalink (share) | v2: JSON `{v:2,y,c?,p?,l?}` → pako zlib deflate → base64url hash; restores YAML + config + lockfile + file path on load. v1 legacy: raw YAML deflate + standard base64 (config empty). P2: if URL/hash too long, retry YAML-only; else clipboard bundle. See §4.9. |
| URL fetch | Fetch remote YAML by URL with validation and GitHub blob→raw conversion |
| Toast notifications | Dismiss button + Escape key (capture phase), auto-dismiss with configurable duration |
| Apply all fixes | Autofix with priority ordering; network fixes only with `enable-network` in the config, and never for a step that the lockfile covers (§3.3) |
| Version badge | Shown after WASM startup, links to GitHub Release page |
| Color theme | System / Light / Dark cycle with localStorage persistence |
| Runtime crash detection | Stops calls, shows reload prompt |
| Flow tab | Result / Flow tab switch in the results column. Flow renders the flow-json document as an SVG graph (D3) with two structural levels: the `needs` job DAG (edges drawn from the transitively reduced `reducedNeeds`, GitHub-style; hover closures use the full `needs` semantics), and an **intra-job step flow** inside each job box (main lane top-to-bottom; `background: true` steps fork into dashed side lanes; `wait`/`wait-all` join them; `cancel` cuts them with a dashed red edge; `parallel` boundaries hold simultaneous children). Reusable-workflow call jobs (flow-json `kind: "reusable"`) are marked unmistakably: dashed border, info-tinted header, and an explicit `⧉ reusable · uses: …` meta label. Matrix jobs render a GitHub-like **folder tab** (`Matrix (N)`) above the card at every LOD, plus a variants line (`N variants: …`, capped chips). Within a column, jobs sort by needs signature so same-needs jobs are vertical neighbors; **at lod0 each same-needs run renders as one group card** (frame around the members, member incoming edges hidden, one group edge per shared dependency) — GitHub-style, because job relationships matter more than step detail when zoomed out. Declared runtime settings render as a job info line (`⏱ 15m · env: production`, hidden at lod0, full text on hover — permissions are detail-panel only since even two scopes truncate on the node) and as step label suffixes (`⏱5m` timeout, `↷` continue-on-error) whose markers survive label truncation. The step detail panel additionally shows `working-directory` (run) and `with` inputs (uses); the background note reflects the flow-json `backgroundOutcome` field computed by Seiton.Core (`waits for this step` / `cancelled` / `do not wait`) — the UI never re-derives it. A workflow context strip (`#flow-workflow-info`) above the graph shows one chip per trigger event plus a concurrency chip; the schedule chip (`on: schedule (N)`) and the concurrency chip are buttons that open the detail panel — schedule lists each cron with its seiton `timezone` extension (UTC default), concurrency shows group / cancel-in-progress / queue — consistent with the node click → detail interaction. **LOD by wheel / pinch** (continuous zoom at the pointer; when `k` crosses a band edge the LOD tier shifts with layout compensation — scroll feels like zooming, not a discrete toggle): lod0 compact job cards + `N steps` summary; lod1 tighter cards with simplified step labels; lod2 full cards and labels. **Display scale** is also adjustable via Zoom out / Reset / Zoom in toolbar. Interactions: d3.zoom pan/zoom (fit-relative minimum–3×, fit-to-view on render), **hover a job → needs-chain highlight** (the transitive `needs` closure — upstream dependencies and downstream dependents — plus the edges between related jobs stay at full opacity with thicker accent edges while everything else dims), click job header / step node / parallel child → **selection highlight** (accent border, exactly one node at a time) + detail panel (matrix variants list, background note, node diagnostics) + **editor line highlight** (`flow-hl-line` background over the node's `line..endLine`, extended to the deepest descendant end line for parallel boundaries, boundary-spill lines trimmed via other nodes' start lines; editor scrolls the range into view; cleared on reselection, re-render, and switching back to the Result tab). **Diagnostic markers**: lint diagnostics map to flow nodes by source line (`line`/`endLine` from flow-json; innermost step wins, boundary-line overlaps resolved by greatest start line) — jobs get an aggregated `✖N ⚠N ℹN` header badge (visible at every LOD), steps get a severity dot with hover tooltip. Refreshed on tab activation and after each lint while the Flow tab is active; skipped when source + path + diagnostics unchanged. |
| Mermaid tab | Displays the same Seiton.Core-derived workflow structure as `flow-mermaid` source, with Copy producing a fenced GitHub Markdown block. Preview renders the source through mermaid.js and toggles back with Source. The rendered SVG supports pointer drag, wheel/pinch zoom, and Zoom out / Fit / Zoom in controls. Initial render and Fit show the complete diagram; that fit scale is the zoom-out minimum. |

The Flow toolbar provides Zoom out, Reset, and Zoom in buttons in addition to pointer/touch zoom. Reset restores the current graph's initial fit-to-view transform; all three controls are disabled when no graph is rendered.

Selecting a Flow node always highlights its source range in the editor. Wide layouts also scroll the editor range into view; narrow/mobile layouts preserve the current page position so tapping nodes does not jump away from the Flow graph.

### 4.2 Toast System

- Container: `#toast-stack` (fixed position, top of viewport)
- Independent from diagnostic results — lint results table is never cleared by toast operations
- Dismiss: dedicated `button.toast__dismiss` or **Escape** key (document capture phase, dismisses topmost toast)
- ARIA: `role="alert"` for error, `role="status"` for success/info
- Auto-dismiss durations: error = 8s, success = 3.8s, info = 4.2s
- URLs in toast body text and diagnostic messages are auto-linkified; link clicks do not propagate to toast dismiss

### 4.3 URL Fetch

- **Validation** (`looksLikePlausibleHttpFetchUrl`):
  - Protocol: http(s) only
  - Valid hosts: `localhost`, IPv4, IPv6, hostnames with ≥ 2 labels
  - Empty input → button disabled, title "Enter a YAML URL first"
  - Invalid input → button disabled, title "Incomplete URL"
  - During fetch → both input and button disabled
- **GitHub blob→raw normalization**: `github.com/{owner}/{repo}/blob/{ref}/{path}` → `raw.githubusercontent.com/{owner}/{repo}/{ref}/{path}`
- **Fetch options**: `mode: 'cors'`, `redirect: 'follow'`, `cache: 'no-store'`
- **Error handling**: HTTP failure or HTML content-type → toast notification (results pane preserved)
- **Enter key**: on empty/invalid input, shows info toast only (no fetch); restores focus to input after toast
- **Overlapping requests**: blocked via `fetchInFlight` flag

### 4.4 Color Theme

- **Default**: dark (`:root` tokens define dark palette)
- **System tracking**: `prefers-color-scheme: light` overrides via `:root:not([data-theme])` selector
- **Manual override**: footer button cycles **System → Light → Dark**
- **Persistence**: `localStorage` key `seiton-playground-color-mode` (`light`/`dark` stored; `system` removes key)
- **FOUC prevention**: inline `<script>` in `<head>` (before CSS) reads storage and sets `data-theme` + `meta[name=color-scheme]`
- **CodeMirror themes**: dark = `material-darker`, light = `default`. System mode tracks OS `change` event.
- **Gutter markers**: use `var(--danger)` / `var(--warning)` / `var(--info)` CSS custom properties

### 4.5 OGP and Twitter Card Metadata

| Meta Tag | Content |
|---|---|
| `<title>` | `seiton playground` |
| `meta[name=description]` | `A security-focused linter & fixer for GitHub Actions in your browser` |
| `meta[name=twitter:card]` | `summary_large_image` |
| `meta[name=twitter:image]` | `https://guitarrapc.github.io/seiton/ogp.png?v=2` |
| `meta[name=twitter:title]` | `seiton playground \| Try in your browser` |
| `meta[name=twitter:description]` | `A security-focused linter & fixer for GitHub Actions` |
| `meta[property=og:type]` | `website` |
| `meta[property=og:url]` | `https://guitarrapc.github.io/seiton/` |
| `meta[property=og:title]` | `seiton playground \| Try in your browser` |
| `meta[property=og:image]` | `https://guitarrapc.github.io/seiton/ogp.png?v=2` |
| `meta[property=og:description]` | `A security-focused linter & fixer for GitHub Actions` |
| `meta[property=og:site_name]` | `seiton playground` |
| `meta[name=apple-mobile-web-app-title]` | `seiton playground` |

- OGP image: `ogp.png` with cache-bust query (`?v=2`)
- Favicon: light/dark variants via `media="(prefers-color-scheme: ...)"` (`favicon.png` / `favicon-dark.png`)

### 4.6 Page Structure

```
<html lang="en">
  <head>
    meta (charset, viewport, color-scheme, description, OGP, twitter:card, apple-mobile-web-app-title)
    link rel="icon" (light/dark variants with prefers-color-scheme media query)
    link rel="preconnect" (cdnjs.cloudflare.com, cdn.jsdelivr.net)
    inline <script> (FOUC prevention)
    CodeMirror CSS (CDN, non-blocking)
    style.css (fingerprinted filename)
    CodeMirror JS (CDN, defer)
  </head>
  <body>
    <nav #header-bar>
      <header> (site title + logo, #playground-version badge, tagline)
      <div #controls> (permalink, URL fetch, file-type select, sample select)
    </nav>
    <div #toast-stack aria-live="polite">
    <main>
      <section #linter>
        editor pane (#editor-wrap > #editor + #apply-fixes-btn
                     + #config-panel (toggle + Config/Lockfile tabs + template selects
                                      + #config-tabpanel (#config-editor) / #lockfile-tabpanel (#lockfile-editor)))
        results pane (.results-column > #loading + #results-tab-bar (Result/Flow/Mermaid tabs)
                      + #result-panel (#lint-result + #success-msg)
                      + #flow-panel (#flow-empty + #flow-graph + #flow-detail)
                      + #mermaid-panel (#mermaid-empty + #mermaid-output + #mermaid-preview))
      </section>
    </main>
    <section .playground-about>
    <section .resources>
    <footer> (GitHub link, copyright, #theme-cycle-btn)
    <script type="module" src="main.js">
  </body>
</html>
```

### 4.7 Responsive Layout

| Breakpoint | Behavior |
|---|---|
| ≤ 639.98px | Controls row horizontal scroll, grid collapse to single column |
| ≤ 880px | Reduced padding, narrower layout |
| Desktop | Two-column grid: editor (left, YAML editor + collapsible config panel stacked vertically) + results (right, sticky with independent scroll, max 100dvh) |

The config panel header wraps at every width, so the toggle, the Config and Lockfile tabs, and the template select never overflow a narrow screen. The tabs are inside the panel so that they do not move the results on any layout.

### 4.8 External Dependencies (CDN)

| Library | Version | Purpose | Integrity |
|---|---|---|---|
| CodeMirror 5 | 5.65.16 | YAML editor (codemirror.min.js + yaml mode + active-line addon) | SRI hash pinned |
| CodeMirror material-darker | 5.65.16 | Dark theme | SRI hash pinned |
| pako | 2.1.0 | Permalink deflate/inflate (ESM import) | — |
| D3.js | 7.9.0 | Flow tab graph rendering (zoom/pan, selection, edge paths); UMD global `d3` | SRI hash pinned (sha512) |

CSS resources use non-blocking loading pattern (`media="print"` + `onload` swap + `<noscript>` fallback).

### 4.9 Share URL Payload (v2)

| Item | Value |
|---|---|
| Codec module | `share-payload.js` (browser); `PlaygroundSharePayload` in `Seiton.Playground.Core` (tests/benchmarks; must stay in sync) |
| v2 JSON keys | `v` (2), `y` (workflow YAML), optional `c` (config), optional `p` (file path), optional `l` (lockfile; added without a version change, because decoders ignore unknown keys) |
| Compression | pako / zlib deflate |
| v2 encoding | base64url (no `+` `/` padding) |
| v1 legacy decode | standard base64 + raw YAML bytes (no JSON wrapper) |
| Limits | hash ≤ 16384 chars; full URL ≤ 8192 chars |
| P2 fallback order | full v2 → YAML-only v2 (no config, no lockfile) → clipboard text bundle with `--- config ---` and `--- lockfile ---` sections (no URL update) |
| Restore on load | YAML → editor; config → config panel + `SetConfig` after WASM ready; lockfile → Lockfile tab + `SetLockfile` after WASM ready (of the editor content, which also covers a sample picked before then), with the Lockfile tab shown when there is no config; path → file selector when option exists |
| Decode failure | Toast + default sample YAML |

---

## 5. Deployment

### 5.1 Method

GitHub Actions `actions/deploy-pages` (Pages artifact approach). No `gh-pages` branch.

### 5.2 Workflow Triggers

| Trigger | Behavior |
|---|---|
| `push.tags: ["v*"]` | Automatic deploy on release tag |
| `workflow_dispatch` | Manual re-deploy of an existing tag (validates tag existence via API) |

### 5.3 Workflow Dispatch Behavior

- Tag input is normalized (accepts with or without `v` prefix)
- Tag existence is validated via GitHub API (`gh api`) before proceeding
- Each job has explicit `timeout-minutes`

### 5.4 Security Posture

- Top-level `permissions: {}` (least privilege)
- Per-job permissions: `contents: read`, `pages: write`, `id-token: write`
- Checkout with `persist-credentials: false`, `fetch-depth: 0`
- Action references pinned to full commit SHA (exception: `setup-dotnet@main` for pre-release SDK)
- `concurrency.group: pages` with `cancel-in-progress: false`

### 5.5 Static Hosting Requirements

- `.nojekyll` file required (protects `_framework/` directory from Jekyll underscore prefix filtering)
- Fingerprinted + non-fingerprinted assets both emitted (no server-side import map rewriting on GitHub Pages)
- Import map placeholder in HTML is rewritten by the SDK build

### 5.6 Repository Configuration

GitHub Settings → Pages → Source: **GitHub Actions**

---

## 6. Lessons Learned

### 6.1 Unhandled Exceptions at WASM Interop Boundary Are Fatal

WASM runtimes abort on unhandled exceptions crossing the interop boundary. Once aborted, the runtime cannot be restarted without a full page reload.

**Mitigation pattern**:
- WASM side: wrap all exported functions in try/catch; return error information as normal return values
- JS side: detect "runtime already exited" pattern → set `runtimeAlive = false` → suppress all subsequent calls

### 6.2 Synchronous WASM Calls and JS Event Queue

Synchronous WASM calls block the main thread. User input queues at the browser level during lint execution. After completion, queued `change` events cascade.

**Mitigation pattern**:
1. `lintInProgress` flag (re-entry prevention)
2. `lintPendingRetry` flag (post-completion retry with debounce)
3. `lastLintedSource`/`lastLintedFilePath` (idempotency check)

### 6.3 Static Hosting and WASM Framework Assets

- `_framework/` directory requires `.nojekyll` due to underscore prefix
- Static hosts without import map support (GitHub Pages) require both fingerprinted and non-fingerprinted file output

### 6.4 Flow Tab: LOD vs Display Zoom

LOD (lod0/lod1/lod2) is driven by **wheel / pinch on the graph**. Each wheel tick applies continuous zoom at the pointer; when `k` crosses `LOD_DROP_K` / `LOD_RISE_K` band edges the LOD tier shifts with layout compensation (`LOD_COMPENSATE_EXP`). **Zoom toolbar buttons** (and Reset) change display scale independently; d3 drag pans. Reset restores lod2 plus fit-to-view scale.

### 6.5 Flow Tab: Derived Flow Data Comes from the Contract

Everything the flow tab shows about workflow semantics — reduced edges (`reducedNeeds`), background join status (`backgroundOutcome`), matrix combinations, source line ranges — is computed by Seiton.Core and read from flow-json. JS-side derivation was tried for the background status and reverted: a second interpreter of the same YAML inevitably drifts from CLI consumers.

### 6.6 Flow Tab: Small Rendering Traps

- **Append marker suffixes after truncation**: step labels carry `⛊` / `⏱Nm` / `↷` markers in a separate `flow-step__marks` tspan; truncating the combined string cuts the markers off on long names. Truncate the base label to `max - markers.length`, then append. Markers are hidden at lod1 so mid-zoom labels stay readable without empty boxes.
- **Step frames and labels are paired**: hiding labels while leaving step rects visible looked like a rendering bug; lod1 now shows simplified labels instead of blank boxes.
- **LOD layout is per-tier, not CSS-only**: reserving full step-graph height while hiding inner content at lod0 made job cards huge and unreadable when zoomed out; each LOD tier now has its own measured card size.
- **lod0 group cards hide member edges**, so the hover needs-chain highlight does not extend to the aggregated group edges (they only dim). Known limitation; acceptable because hover exploration happens at closer zoom.
- **D3 is loaded as a UMD script with a sha512 SRI** (from the cdnjs API): the HTML contract test counts exactly five `sha384-` integrity attributes for CodeMirror, so a sha512 digest adds a pinned dependency without breaking that assertion.
- **Share payload intentionally excludes flow tab state**: the flow re-derives from the shared YAML the moment the tab opens, so tab state is ephemeral UI state with nothing worth sharing.

---

## 7. References

- [actionlint playground source](https://github.com/rhysd/actionlint/tree/main/playground)
- [CodeMirror 5](https://codemirror.net/5/)
- [pako (zlib for browser)](https://github.com/nicolo-ribaudo/pako)
- [D3.js](https://d3js.org/) (flow tab graph rendering)
- [Mermaid flowchart syntax](https://mermaid.js.org/syntax/flowchart.html) (flow-mermaid output target)
