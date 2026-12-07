# Seiton Design

## About this document

Use these principles to make decisions about Seiton's specifications, architecture, implementation plans, and implementation. Record the design of each feature or implementation in [specs/](specs/). Record work in progress in [plans/](plans/).

When you propose a change, cite the relevant `DP-*` IDs. State the decisions that follow from those principles. If principles conflict or you cannot follow a principle, document the trade-off and the reason in the relevant specification.

Apply only the principles that relate to the change.

## What is Seiton?

Seiton lints and fixes GitHub Actions files according to the GitHub Actions specification. It gives people and LLMs the same results and clearly states what to do next.

Seiton aims to use only C# and to support NativeAOT and WebAssembly. It aims for performance that benchmarks can demonstrate. It aims to provide an API that is easy to use from the first command.

Seiton parses GitHub Actions workflow files and action metadata files. It reports security risks, behavior that is easy to misunderstand, and mistakes before a workflow runs. It fixes problems automatically when it can do so safely.

Seiton limits its scope to GitHub Actions. General YAML linting, formatting for style preferences, and workflow execution fall outside that scope.

Seiton helps people who write or review workflows find problems before merge and fix those problems themselves.

## Principles

### 1. Report only issues that cause real harm (DP-REAL-HARM)

Rules report the following issues:

- Errors.
- Security risks.
- Incompatibilities.
- Behavior in the specification that users can easily misunderstand.
- Deprecated features that cause specific operational problems.

Exclude rules whose value depends on naming preferences, readability, or team conventions from both the default and opt-in rule sets.

Set severity according to the harm. Use `error` for the following issues:

- Failures at run time.
- Costs without effective limits.
- Vulnerabilities that an attacker can exploit.
- Settings or values that weaken security as written, such as `write-all`, `secrets: inherit`, or plaintext passwords.

Use `warning` for issues that permit execution but create a risk under certain conditions. Also use `warning` for issues that reduce reliability or maintainability.

The ability to detect an issue is insufficient reason to report it. Add a rule only if you can explain the specific harm. Remove a rule if you can no longer explain the harm.

### 2. Use strict defaults for security (DP-STRICT-DEFAULT)

Use strict defaults for security rules. Users can relax these defaults in their configuration. Users can disable any rule or change its severity. They can suppress a rule for a file, job, step, or line.

Record a narrower rule scope or a lower default severity in the release notes, including when the change fixes a bug. Explain the reason using GitHub's behavior. Describe the impact. The owner decides whether to accept the change.

Too many diagnostics can cause users to disable an entire rule, which weakens security. Require users to opt in to diagnostics they cannot act on.

### 3. Follow GitHub's actual behavior (DP-GITHUB-TRUTH)

Use GitHub's official documentation and actual behavior to decide whether a workflow is valid.

Store data from the GitHub specification as generated data. Examples include webhook types, runner labels, and inputs for common actions. Record the sources. Update the data with an explicit command. Keep the changes in the repository so reviewers can inspect them. Build and run Seiton without fetching this data automatically.

Use existing implementations as references when you investigate differences. Check whether their behavior matches GitHub's behavior before you rely on it.

### 4. Tell users how to act on diagnostics (DP-ACTIONABLE)

A diagnostic identifies the location of the token the user must edit. It states the problem. It explains why the problem matters. It tells the user how to fix the problem.

Equivalent values produce the same diagnostic, even if they use different quotes or escapes. The same input produces the same diagnostics in the same order.

### 5. Apply only safe fixes (DP-SAFE-FIX)

Offer an automatic fix only if it preserves meaning in common cases and the description explains what it changes. Preserve the original formatting, including indentation, line endings, quotes, and whitespace. Check that the fixed document is valid YAML at the edited location.

Omit the automatic fix if it cannot preserve intent or formatting, or if you cannot check validity. Report the diagnostic and explain how to fix the issue even when no automatic fix exists.

A fix must respect the intent of the rule. For example, replace `write-all` with `{}` to apply stricter permissions. Suppressing the diagnostic would leave the permissive setting in place.

### 6. Keep local results reproducible (DP-OFFLINE)

Parsing and linting run without network access. Seiton keeps workflow contents local. The Playground runs in the browser and keeps input there.

Features that need the network run only when the user explicitly enables them. These features include pinning to a SHA or digest and online audit rules. They run in a separate stage from linting. A network failure leaves the local lint results unchanged.

### 7. Treat input as untrusted (DP-UNTRUSTED-INPUT)

Seiton reads untrusted workflows and configuration files in CI, including files from pull requests from forks.

Return diagnostics for problematic input. For every input, prevent crashes, hangs, and unbounded memory use. Limit nesting depth, alias expansion, and configuration file size.

When resolving a local reference, stop if the path leaves the repository. Report a diagnostic for that path. Design Seiton so that untrusted input cannot turn Seiton into an attack path.

### 8. Prioritize real workflows and document limits (DP-REALISTIC)

Make sure Seiton works correctly for workflows that people write in practice. Give these workflows priority.

Report forms that users have no reason to write, such as escapes in `uses:`. Report the form itself. Do not interpret it in each rule. If an issue occurs only with input that does not occur in practice, report the issue and leave it unfixed.

Record unsupported cases and cases that Seiton cannot assess in the specification's "Still open" section. Record these cases in the user documentation as well. Make these limits explicit.

If a CI check finds a product issue, fix the product. Keep the check in force.

### 9. Make the first command useful (DP-FIRST-COMMAND)

Run `seiton` without arguments to lint workflows in the repository. The default rules work without a configuration file. Users can adopt flags, a configuration file, and rule-specific settings as needed.

Design settings around what users want to do. Place each rule's settings near that rule. Keep internal concepts out of configuration keys.

A feature that the configuration file enables remains active without a flag. Flags override specific settings. Other settings in the file still apply.

### 10. Use one contract with clear boundaries (DP-ONE-CONTRACT)

Keep the logic for parsing, linting, fixing, and normalizing configuration in Seiton.Core. The CLI and Playground are thin wrappers that call the same Core. Core also calculates derived values for display and exposes them through its contract. The UI uses those values directly.

The parser can operate without rules. The linter uses the workflow structure that the parser produces. When a change crosses a boundary, update the specifications on both sides together.

Define the required behavior in specifications and tests. If the implementation and the specification disagree, check the current facts before you decide which behavior to require.

### 11. Base decisions on measurements (DP-MEASURE)

Use benchmarks to assess run time and memory allocations. Measure before and after each change. Keep `Mean` and `Allocated` for parsing and linting within 10% above their values before the change. Apply this limit even when the change adds only one rule.

Check `Allocated` first because timing measurements vary. If a result improves by more than you expect, check for incorrect behavior before you attribute the change to higher performance.

Justify every increase in `Allocated`. Reject memory allocations that lack a reason.

Once Gen0 collections reach zero, check whether further reductions justify the added complexity. After an architecture change, measure past optimizations again. Remove optimizations that no longer help.

### 12. Use data-oriented design (DP-DATA-ORIENTED)

Represent domain state as simple data with clear types. Make transformations deterministic. Isolate access to I/O, the network, time, and the environment in layers at the boundaries.

Use inheritance, service layers, or interface indirection only when measurements demonstrate a recurring need. Avoid polymorphism except at narrow extension points, such as rules.

Lower complexity is a reason to change the design. Simplify lifetime management or pooling when possible, even if speed is outside the scope of the change.

### 13. Support NativeAOT and WebAssembly (DP-AOT-WASM)

Distribute the CLI as a single NativeAOT binary. Run the Playground on WebAssembly. Treat NativeAOT and WebAssembly as first-class environments, like the JIT configuration for development.

Avoid reflection and dynamic code generation. A change is complete only when it works and meets its performance goals beyond the JIT configuration.

Keep package dependencies to a minimum. Core has one external dependency, the VYaml YAML reader. Add a dependency only if it works with NativeAOT, trimming, and WebAssembly.

## The Playground

The Playground lets users try Seiton without installing it. It also helps ensure continued WebAssembly support. AOT-compiled WebAssembly parses and lints in the browser without a server.

---

## 日本語版

この文書は、Seitonの仕様、アーキテクチャ、実装計画、実装を判断するための上位原則です。個々の機能や実装の設計は[specs/](specs/)に、進行中の作業は[plans/](plans/)に記録します。

変更を提案するときは、関係する`DP-*`IDと、その原則から導かれる判断を明示します。原則間に競合がある場合や、原則に従えない場合は、暗黙に例外を作らず、トレードオフと理由を該当するspecに記録します。

各原則をすべての変更へ機械的に適用する必要はありません。関係しない原則は関係しないものとして扱います。

## Seitonとは

Seitonは、GitHub Actionsの仕様に基づくLinter/Fixerです。人間が使ってもLLMが使っても、常に同じ結果を返し、次に行うべき対応を明確に示します。
純粋なC#による実装、NativeAOTとWebAssemblyへの対応、計測に裏付けられた性能、1コマンドから気持ちよく使えるAPIを追求します。

Seitonは、GitHub Actionsのworkflowファイルとaction metadataファイルを解析し、セキュリティリスク、仕様の罠、間違いを実行前に報告します。機械的に安全に直せるものは修正します。

Seitonは、YAML一般のLinterではありません。書き方の好みを揃えるフォーマッターでも、workflowを実行するツールでもありません。

Seitonは、workflowを書く人とレビューする人が、mergeする前に問題を知り、自分で直せる状態をつくるための道具です。

## 原則

### 1. 実害のあるものだけを報告する（DP-REAL-HARM）

ルールが報告するのは、間違い、セキュリティリスク、非互換、誤解しやすい仕様の罠、運用上の不利益が具体的な非推奨機能です。命名の好み、読みやすさ、チームの流儀に価値が依存するものは、既定でもopt-inでもルールにしません。

重大度も実害で決めます。実行時に失敗するもの、コストの歯止めができていないもの、悪用できる脆弱性、書かれた内容でセキュリティを損なうもの（`write-all`、`secrets: inherit`、平文パスワード）はerrorです。実行はでき、条件が重なるとリスクになるもの、信頼性や保守性を下げるものはwarningです。

検出できることを、報告する理由にしません。不利益を具体的に説明できないルールは追加せず、説明できなくなったルールは削除します。

### 2. セキュリティバイデフォルト（DP-STRICT-DEFAULT）

セキュリティに関わるルールの既定は、厳格な判断を優先します。

Seitonは厳格な既定を提供し、緩めるかどうかは利用者が自分の設定で決めます。すべてのルールは利用者が無効化、重大度を変更でき、ファイル、job、step、行の単位で抑制できます。

既存ルールの適用範囲を狭める変更や、既定の重大度を下げる変更は、不具合修正として暗黙に反映せずリリースノートで触れます。GitHubの挙動に基づく根拠と影響を示し、オーナーの判断を経て変更を受け入れます。

報告が多すぎてルールごと無効化されることはセキュリティを棄損します。このため、利用者が直しようのない報告は、既定から外してopt-inにします。

### 3. GitHubの実際の挙動が正（DP-GITHUB-TRUTH）

何が正しいworkflowかを決めるのは、GitHubの公式ドキュメントと実際の挙動です。

GitHubの仕様に由来するデータ（webhookの型、runnerラベル、主要なactionの入力など）は、出所を記録した生成データとして持ちます。更新は明示的なコマンドで行い、差分をレビューできる形でリポジトリに残します。ビルド時や実行時に暗黙に取得しません。

先行実装は数多ありますが、これらは差分を検証するための参考にすることはあっても挙動として正しいことは保証しません。

### 4. 推測可能な診断情報を出す（DP-ACTIONABLE）

診断は、利用者が編集すべきトークンの位置を指し、何が問題で、なぜ問題で、どう直すかを伝えます。

同じ値は、引用符やエスケープなどの書き方が違っても、同じ診断になります。同じ入力には、同じ診断を同じ順序で出力します。

### 5. 壊すなら直さない（DP-SAFE-FIX）

自動修正は、一般的なケースで意味を変えず、説明を読めば何が変わるかわかるものに限ります。インデント、改行コード、引用符、空白といった元の書式を保ち、修正後の文書がその位置でYAMLとして妥当であることを確認します。

意図を保てない変換、書式を保てない変換、妥当性を確認できない変換は自動修正を意図的につけません。自動修正がなくても、診断と直し方の案内は出します。

修正は、ルールの意図を回避する手段になってはいけません。例えば、`write-all`の修正は抑制ではなく`{}`を用いて、より厳格に安全な適用を好みます。

### 6. 手元での完結と再現（DP-OFFLINE）

解析とlintはネットワークにアクセスしません。workflowの内容を外部へ送信しません。Playgroundもブラウザ内で完結し、入力をサーバーへ送りません。

ネットワークを必要とする機能（SHAやdigestへのpin、オンライン監査ルール）は、利用者が明示的に有効にしたときだけ、lintとは別の段階として動きます。ネットワークに失敗しても、ローカルのlint結果は変わりません。

### 7. 入力を信用しない（DP-UNTRUSTED-INPUT）

Seitonは、forkからのPull Requestを含む、信頼できないworkflowと設定ファイルをCIで読みます。

どのような入力でも、クラッシュ、ハング、際限のないメモリ消費を起こさず、診断として返します。入れ子の深さ、エイリアスの展開、設定ファイルの大きさには上限を設けます。

ローカル参照の解決は、リポジトリの外へ出るパスを辿りません。黙って無視もせず、診断します。入力の内容によって、Seiton自身が攻撃の経路にならないよう厳密に設計します。

### 8. 現実のworkflowを優先し限界を示す（DP-REALISTIC）

現実に書かれるworkflowで正しく動くことを優先します。

書く理由のない表記（`uses:`のエスケープなど）は、各ルールで解釈して追わず、その表記自体を報告します。現実には現れない入力だけで起きる問題は、直すのではなく報告します。

対応していないこと、判定できないことは、specの"Still open"と利用者向けドキュメントに記録します。対応しているかのように見せません。

CIの検証が製品の問題を検出したときは、検証を緩めて通さず、製品側を直します。

### 9. 1コマンドから使える（DP-FIRST-COMMAND）

`seiton`を引数なしで実行すれば、リポジトリのworkflowをlintできます。設定ファイルは任意であり、なくても既定のルールで価値が出ます。必要になったときに、フラグ、設定ファイル、ルール固有の設定へ段階的に移行できます。

設定は利用者が何をしたいかから逆算します。ルールの設定はルールの近くに置き、内部の概念は設定キーとして露出しません。

設定ファイルで有効にしたものは、フラグがなくても有効です。フラグは設定を上書きするだけで、無視しません。

### 10. 1つの契約と明確な境界（DP-ONE-CONTRACT）

解析、lint、修正、設定の正規化のロジックは、Seiton.Coreだけに置きます。CLIとPlaygroundは薄いラッパーであり、同じCoreを呼びます。表示のために導出する情報も、UI側で再計算せず、Coreで計算して契約に載せます。

Parserはルールなしで再利用でき、Linterはworkflowの構造を再解析しません。境界をまたぐ変更は、両側のspecを同時に更新します。

振る舞いの正しさはspecとテストで明示します。実装とspecが食い違うときは、正しいのは何か最新状況を確認して判断します。

### 11. 判断は計測に基づく（DP-MEASURE）

性能とアロケーションは、推測ではなくベンチマークで判断します。変更の前後で計測し、解析とlintのMeanとAllocatedを変更前の+10%以内に保ちます。ルールを1つ足す変更も例外ではありません。

時間の計測値は揺れるため、まずAllocatedで判定します。不自然に良い数値は、高速化ではなく正しさの破綻を疑います。

Allocatedが増えるケースは、必ず根拠があります。根拠のないメモリアロケーションは許しません。

最適化には止めどころがあります。Gen0のコレクションが0回になった先の削減は、複雑さに見合うかを先に確認します。アーキテクチャが変わったら、過去の最適化がまだ効いているかを測り直し、効かなくなったものは削除します。

### 12. データ指向（DP-DATA-ORIENTED）

ドメインの状態は、単純で型の明確なデータとして表現し、変換は決定的に保ちます。I/O、ネットワーク、時刻、環境へのアクセスは、境界の層に隔離します。

継承、サービス層、インターフェースによる間接化は、計測された繰り返しの必要があるときだけ導入します。多態は、ルールのような狭い拡張点に限り、原則として避けます。

複雑さを減らすことは変更の理由になります。速度が目的でなくても、寿命管理やプールの仕組みを減らせるなら設計を変えます。

### 13. NativeAOTとWebAssemblyの動作を担保する（DP-AOT-WASM）

CLIはNativeAOTの単一バイナリとして配布し、PlaygroundはWebAssemblyで動きます。どちらも、JITで動く開発時の構成と同じ第一級の実行環境です。

リフレクションと動的コード生成を使いません。JITでだけ動く実装、JITでだけ速い実装を、完成として扱いません。

依存パッケージは最小に保ちます。Coreの外部依存はYAMLリーダー（VYaml）だけです。依存を足すときは、NativeAOT、トリミング、WebAssemblyのすべてで動くことを条件にします。

## Playground

Playgroundは、インストールせずにSeitonを試せる場であり、WebAssembly対応を継続的に担保するものです。
AOTコンパイルされたWebAssemblyが、サーバーに依存せずブラウザ上で解析とlintを実行します。
