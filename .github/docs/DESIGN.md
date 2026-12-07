# Seiton Design

## About this document

Use these principles to make decisions about Seiton's specifications, architecture, implementation plans, and implementation. Record the design of each feature or implementation in [specs/](specs/). Record work in progress in [plans/](plans/).

When you propose a change, cite the relevant `DP-*` IDs. State the decisions that follow from those principles. If principles conflict or you cannot follow a principle, document the trade-off and the reason in the relevant specification.

Apply only the principles that relate to the change.

## What is Seiton?

Seiton lints and fixes GitHub Actions files according to the GitHub Actions specification. It parses workflow files and action metadata files. It reports security risks, behavior that is easy to misunderstand, and mistakes before a workflow runs. It fixes problems automatically when it can do so safely.

Seiton limits its scope to GitHub Actions. General YAML linting, formatting for style preferences, and workflow execution fall outside that scope.

Seiton gives people and LLMs the same results. It clearly states what to do next, so that users know what the problem is in GitHub Actions and can fix it themselves.

Seiton aims to use only C# and to support NativeAOT and WebAssembly. It aims for performance that benchmarks can demonstrate. It aims to provide an API that is easy to use from the first command.

## Principles

### 1. Report only issues that cause real harm (DP-REAL-HARM)

Rules report the following issues:

- Mistakes.
- Security risks.
- Incompatibilities.
- Behavior in the specification that users can easily misunderstand.
- Deprecated features that cause specific operational problems.

Exclude rules whose value depends on naming preferences, readability, or team conventions from both the default and opt-in rule sets.

Set severity according to the harm.

The ability to detect an issue is insufficient reason to report it. Add a rule only if you can explain the specific harm. Remove a rule if you can no longer explain the harm.

### 2. Use strict defaults for security (DP-STRICT-DEFAULT)

Use strict defaults for security rules. Users can relax these defaults in their configuration.

Do not narrow the scope of a rule or lower its default severity silently.

Too many diagnostics can cause users to disable an entire rule, which weakens security. Require users to opt in to diagnostics they cannot act on.

### 3. Follow GitHub's actual behavior (DP-GITHUB-TRUTH)

Use GitHub's official documentation and actual behavior to decide whether a workflow is valid.

Use existing implementations as references when you investigate differences. Check whether their behavior matches GitHub's behavior before you rely on it.

### 4. Tell users how to act on diagnostics (DP-ACTIONABLE)

A diagnostic identifies the location of the token the user must edit. It states the problem. It explains why the problem matters. It tells the user how to fix the problem.

Equivalent values produce the same diagnostic, even if they use different quotes or escapes. The same input produces the same diagnostics in the same order.

### 5. Apply only safe fixes (DP-SAFE-FIX)

Offer an automatic fix only if it preserves meaning in common cases and the description explains what it changes. Preserve the original formatting. Check that the fixed document is valid.

Omit the automatic fix if it cannot preserve intent or formatting, or if you cannot check validity. Report the diagnostic and explain how to fix the issue even when no automatic fix exists.

A fix must respect the intent of the rule.

### 6. Keep local results reproducible (DP-OFFLINE)

Parsing and linting run without network access. Seiton keeps workflow contents local.

Features that need the network run only when the user explicitly enables them. A network failure leaves the local lint results unchanged.

### 7. Treat input as untrusted (DP-UNTRUSTED-INPUT)

Seiton reads untrusted workflows and configuration files in CI, including files from pull requests from forks.

Return diagnostics for problematic input. For every input, prevent crashes, hangs, and unbounded memory use. Design Seiton so that untrusted input cannot turn Seiton into an attack path.

### 8. Prioritize real workflows (DP-REALISTIC)

Make sure Seiton works correctly for workflows that people write in practice. Give these workflows priority.

Do not make the implementation more complex for issues that occur only with input that does not occur in practice. Do not interpret forms that users have no reason to write. Report the form itself.

### 9. Make the first command useful (DP-FIRST-COMMAND)

Run `seiton` without arguments to lint workflows in the repository. The default rules work without a configuration file. Users can adopt more detailed settings as needed.

Design settings around what users want to do.

### 10. Base decisions on measurements (DP-MEASURE)

Use benchmarks to assess run time and memory allocations. Measure before and after each change. Do this even when the change adds only one rule.

Reject memory allocations that lack a reason.

Optimization has a stopping point. Check whether further reductions justify the added complexity before you continue. Remove optimizations that no longer help.

### 11. Support NativeAOT and WebAssembly (DP-AOT-WASM)

Treat NativeAOT and WebAssembly as first-class environments, like the JIT configuration for development. Distribute the CLI as a single NativeAOT binary that does not need the .NET runtime. Provide the Playground on AOT-compiled WebAssembly so that users can try Seiton without installing it.

Avoid reflection and dynamic code generation. A change is incomplete if it works only on JIT or is fast only on JIT.

Keep package dependencies to a minimum. Add a dependency only if it works with NativeAOT, trimming, and WebAssembly.

---

## 日本語版

この文書は、Seitonの仕様、アーキテクチャ、実装計画、実装を判断するための上位原則です。個々の機能や実装の設計は[specs/](specs/)に、進行中の作業は[plans/](plans/)に記録します。

変更を提案するときは、関係する`DP-*`IDと、その原則から導かれる判断を明示します。原則間に競合がある場合や、原則に従えない場合は、暗黙に例外を作らず、トレードオフと理由を該当するspecに記録します。

関係する原則だけを適用します。

## Seitonとは

Seitonは、GitHub Actionsの仕様に基づくLinter/Fixerです。workflowファイルとaction metadataファイルを解析し、セキュリティリスク、仕様の罠、間違いを実行前に報告します。機械的に安全に直せるものは修正します。

Seitonは、YAML一般のLinterではありません。書き方の好みを揃えるフォーマッターでも、workflowを実行するツールでもありません。

人間が使ってもLLMが使っても、常に同じ結果を返します。GitHub Actionsとして何が問題かを知り、自分で直せるよう、次に行うべき対応を明確に示します。

純粋なC#による実装、NativeAOTとWebAssemblyへの対応、計測に裏付けられた性能、1コマンドから気持ちよく使えるAPIを追求します。

## 原則

### 1. 実害のあるものだけを報告する（DP-REAL-HARM）

ルールが報告するのは、間違い、セキュリティリスク、非互換、誤解しやすい仕様の罠、運用上の不利益が具体的な非推奨機能です。命名の好み、読みやすさ、チームの流儀に価値が依存するものは、既定でもopt-inでもルールにしません。

重大度も実害で決めます。

検出できることを、報告する理由にしません。不利益を具体的に説明できないルールは追加せず、説明できなくなったルールは削除します。

### 2. セキュリティバイデフォルト（DP-STRICT-DEFAULT）

セキュリティに関わるルールの既定は、厳格な判断を優先します。利用者自身の判断で緩めることを可能にします。

既存ルールの適用範囲を狭める変更や、既定の重大度を下げる変更は、暗黙に行いません。

報告が多すぎてルールごと無効化されることはセキュリティを棄損します。このため、利用者が直しようのない報告は、既定から外してopt-inにします。

### 3. GitHubの実際の挙動が正（DP-GITHUB-TRUTH）

何が正しいworkflowかを決めるのは、GitHubの公式ドキュメントと実際の挙動です。

先行実装は数多ありますが、これらは差分を検証するための参考にすることはあっても挙動として正しいことは保証しません。

### 4. 推測可能な診断情報を出す（DP-ACTIONABLE）

診断は、利用者が編集すべきトークンの位置を指し、何が問題で、なぜ問題で、どう直すかを伝えます。

同じ値は、引用符やエスケープなどの書き方が違っても、同じ診断になります。同じ入力には、同じ診断を同じ順序で出力します。

### 5. 壊すなら直さない（DP-SAFE-FIX）

自動修正は、一般的なケースで意味を変えず、説明を読めば何が変わるかわかるものに限ります。元の書式を保ち、修正後の文書が妥当であることを確認します。

意図を保てない変換、書式を保てない変換、妥当性を確認できない変換は自動修正を意図的につけません。自動修正がなくても、診断と直し方の案内は出します。

修正は、ルールの意図を回避する手段になってはいけません。

### 6. 手元での完結と再現（DP-OFFLINE）

解析とlintはネットワークにアクセスしません。workflowの内容を外部へ送信しません。

ネットワークを必要とする機能は、利用者が明示的に有効にしたときだけ動きます。ネットワークに失敗しても、ローカルのlint結果は変わりません。

### 7. 入力を信用しない（DP-UNTRUSTED-INPUT）

Seitonは、forkからのPull Requestを含む、信頼できないworkflowと設定ファイルをCIで読みます。

どのような入力でも、クラッシュ、ハング、際限のないメモリ消費を起こさず、診断として返します。入力の内容によって、Seiton自身が攻撃の経路にならないよう厳密に設計します。

### 8. 現実のworkflowを優先する（DP-REALISTIC）

現実に書かれるworkflowで正しく動くことを優先します。

現実には現れない入力だけで起きる問題のために、実装を複雑にしません。書く理由のない表記は、解釈して追わず、その表記自体を報告します。

### 9. 1コマンドから使える（DP-FIRST-COMMAND）

`seiton`を引数なしで実行すれば、リポジトリのworkflowをlintできます。設定ファイルは任意であり、なくても既定のルールで価値が出ます。必要になったときに、細かい設定へ段階的に移行できます。

設定は利用者が何をしたいかから逆算します。

### 10. 判断は計測に基づく（DP-MEASURE）

性能とアロケーションは、推測ではなくベンチマークで判断します。変更の前後で計測します。ルールを1つ足す変更も例外ではありません。

根拠のないメモリアロケーションは許しません。

最適化には止めどころがあります。さらなる削減が複雑さに見合うかを先に確認し、効かなくなった最適化は削除します。

### 11. NativeAOTとWebAssemblyの動作を担保する（DP-AOT-WASM）

NativeAOTとWebAssemblyは、JITで動く開発時の構成と同じ第一級の実行環境です。CLIは、ランタイムを必要としないNativeAOTの単一バイナリとして配布します。インストールせずに試せる環境として、AOTコンパイルしたWebAssemblyで動くPlaygroundを提供します。

リフレクションと動的コード生成を使いません。JITでだけ動く実装、JITでだけ速い実装を、完成として扱いません。

依存パッケージは最小に保ちます。依存を足すときは、NativeAOT、トリミング、WebAssemblyのすべてで動くことを条件にします。
