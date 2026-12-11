# Seiton インストール方法 — 実装計画

本書は [docs/installation.md](../../docs/installation.md) に記載されている各インストール方法の実装計画を整理したもの。

## 現状

2026-12-12 時点（v1.9.0）。ドキュメントに記載したチャネルはすべて実装済み。見送りの 3 チャネル（mise、aqua、Winget）だけが残る。

| 方法 | ドキュメント記載 | 実装状態 |
|------|:---:|:---:|
| Prebuilt Binaries（手動 DL） | ✅ | ✅ release.yaml で自動ビルド・公開済み |
| Build from Source | ✅ | ✅ 動作する |
| Homebrew (macOS/Linux) | ✅ | ✅ 本体リポ `Formula/seiton.rb`。Release publish 時に CI が更新（v1.9.0 で動作済み） |
| Scoop (Windows) | ✅ | ✅ [`guitarrapc/scoop-bucket`](https://github.com/guitarrapc/scoop-bucket)、Excavator 更新 |
| Winget (Windows) | ❌ | ❌ 見送り（実績不足で winget-pkgs 審査不可） |
| Docker (GHCR) | ✅ | ✅ Release ワークフローで linux/amd64・arm64 を push |
| mise | ❌ | ❌ 見送り（実績不足でレジストリ登録不可） |
| aqua | ❌ | ❌ 見送り（実績不足で aqua-registry 登録不可） |
| ダウンロード用スクリプト（curl \| sh 等） | ❌ | ❌ 廃止（[`guitarrapc/setup-seiton`](https://github.com/guitarrapc/setup-seiton) に置き換え） |
| GitHub CLI (`gh release download`) | ✅ | ✅ ドキュメントのみ（release workflow の SLSA attestation をそのまま利用） |
| GitHub Action (`guitarrapc/setup-seiton`) | ✅ | ✅ [`guitarrapc/setup-seiton`](https://github.com/guitarrapc/setup-seiton) 公開済み |
| dotnet tool (NuGet) | ✅ | ✅ release workflow がステージし、メンテナが nuget.org で公開する。v1.9.0 で初回公開済み |

### リリースアセット名（現行 release.yaml）

```
seiton-linux-amd64.tar.gz
seiton-linux-arm64.tar.gz
seiton-linux-musl-amd64.tar.gz
seiton-linux-musl-arm64.tar.gz
seiton-osx-amd64.tar.gz
seiton-osx-arm64.tar.gz
seiton-win-amd64.zip
seiton-win-arm64.zip
checksums-sha256.txt
```

> **注意（反映済み）**: Manual 記載のアセット名は `docs/installation.md` で実リリース名に合わせてある。

## ゴールと非ゴール

- **ゴール**: ドキュメントに記載した全チャネルを実装し、ユーザーが実際にインストールできるようにする。
- **非ゴール**: CLI 本体の機能変更。パッケージマネージャの公式リポジトリ（Homebrew core、Scoop Main bucket）への登録（将来検討）。

## 実装フェーズ

優先度とユーザーカバレッジに基づき、以下の順で実装する。

---

### フェーズ 0 — ダウンロードスクリプト — 廃止

**WHY**: `curl | bash` ワンライナーは CI やローカルセットアップで手軽だったが、GitHub Actions では専用 Action の方が簡潔で保守しやすい。

#### 経緯

- 当初 `scripts/download.sh` を main ブランチに配置し、プラットフォーム自動判別・チェックサム検証・SLSA attestation 検証を提供していた。
- [`guitarrapc/setup-seiton`](https://github.com/guitarrapc/setup-seiton) を公開したため、GitHub Actions 向けセットアップは Action に一本化。`scripts/download.sh` は削除。

#### 後継

- **GitHub Actions**: [`guitarrapc/setup-seiton@v1`](https://github.com/guitarrapc/setup-seiton) — リリースバイナリを取得し `PATH` に追加。
- **ローカル / その他 CI**: Homebrew / Scoop / Prebuilt Binaries / Docker / `gh release download` を利用。

**完了条件**: `docs/installation.md` と `docs/usage.md` が setup-seiton を参照し、download.sh への言及がない。

---

### フェーズ 1 — ドキュメント（リリースアセット名の整合）

**WHY**: 手動ダウンロードは既に動作する。文書上のファイル名を実リリースと一致させ、CI 例などは **リリースアーカイブを直接取得する**形で示す。

#### 1-1. ドキュメントのアセット名修正

- `docs/installation.md` の Manual セクション内のファイル名を実際の release アセット名に合わせる。
  - `seiton-windows-x64.zip` → `seiton-win-amd64.zip`
  - `seiton-macos-arm64.tar.gz` → `seiton-osx-arm64.tar.gz`
  - `seiton-linux-x64.tar.gz` → `seiton-linux-amd64.tar.gz`

**完了条件**: 利用者が Releases のアセット名とドキュメントを読み違えない。

---

### フェーズ 2 — Homebrew tap — 完了

**WHY**: macOS/Linux ユーザーの標準インストール手段。tap 方式なら外部審査不要で自律的に運用できる。

#### 2-1. 同一リポに Formula（メンテナ・運用）

- **専用 `homebrew-tap` は不要。** `Formula/seiton.rb` を **Seiton 本体リポジトリ**に置き、`brew tap owner/repo` でそのまま指す（[rhysd/actionlint](https://github.com/rhysd/actionlint) の Cask と同様の「ツール repo を tap する」パターン）。
- push には GitHub App のトークンを使う（`actions/create-github-app-token`、secret `SYNCED_ACTIONS_BOT_APPID` / `SYNCED_ACTIONS_BOT_PRIVATE_KEY`）。

#### 2-2. Formula とリリース連動（実装済み）

- リリースのたびに Formula を更新する必要があるため、Release **Published** 時に `checksums-sha256.txt` から `Formula/seiton.rb` を再生成し、**デフォルトブランチへコミット**する。
- 実装:
  - [scripts/render-homebrew-seiton-formula.sh](../../scripts/render-homebrew-seiton-formula.sh) — Linux/macOS × amd64/arm64
  - [scripts/commit-homebrew-formula.sh](../../scripts/commit-homebrew-formula.sh) — 本体リポで commit / push
  - [.github/workflows/homebrew-formula.yaml](../../.github/workflows/homebrew-formula.yaml) — `release: types: [published]`

**完了条件**: `brew tap <owner>/seiton` → `brew install seiton` が動き、**Release を Publish するたび** Formula が本体 `main`（等）に更新される。

---

### フェーズ 3 — Scoop bucket - 完了

**WHY**: Windows ユーザーの標準パッケージ管理の一つ。JSON マニフェスト 1 ファイルで済み実装コストが低い。

#### 3-1. bucket リポジトリの作成

- `guitarrapc/scoop-bucket` リポジトリを作成。
- `bucket/seiton.json` を配置:
  ```json
  {
    "version": "x.y.z",
    "architecture": {
      "64bit": {
        "url": "https://github.com/guitarrapc/seiton/releases/download/vx.y.z/seiton-win-amd64.zip",
        "hash": "sha256:..."
      },
      "arm64": {
        "url": "https://github.com/guitarrapc/seiton/releases/download/vx.y.z/seiton-win-arm64.zip",
        "hash": "sha256:..."
      }
    },
    "bin": "seiton.exe",
    "checkver": { "github": "https://github.com/guitarrapc/seiton" },
    "autoupdate": {
      "architecture": {
        "64bit": { "url": "https://github.com/guitarrapc/seiton/releases/download/v$version/seiton-win-amd64.zip" },
        "arm64": { "url": "https://github.com/guitarrapc/seiton/releases/download/v$version/seiton-win-arm64.zip" }
      }
    }
  }
  ```

#### 3-2. リリース自動化

- Scoop の `autoupdate` + `checkver` が設定されており、Excavator bot が自動更新

#### 3-3. docs/installation.md の更新

- Scoop セクションのコマンドを bucket 追加込みに:
  ```powershell
  scoop bucket add guitarrapc https://github.com/guitarrapc/scoop-bucket
  scoop install seiton
  ```

**完了条件**: `scoop install seiton` で Windows にインストールできる。

---

### フェーズ 4 — Docker イメージ (GHCR) — 完了

**WHY**: CI/CD パイプラインや Docker ベースのワークフローで利用したいユーザー向け。

#### 4-1. Dockerfile（実装済み）

- リポジトリルート [`Dockerfile`](../../Dockerfile): `gcr.io/distroless/base-debian13:nonroot` + リリースビルド済み Linux AOT バイナリ（glibc）。マルチアーキは Buildx の `TARGETARCH` で `amd64` / `arm64` の `COPY` を切り替え。

#### 4-2. release workflow（実装済み）

- [`.github/workflows/release.yaml`](../../.github/workflows/release.yaml) の **`docker` ジョブ**（`needs: validate, publish`）:
  - `seiton-linux-{amd64,arm64}.tar.gz` を展開して build context を組み立て
  - `docker/setup-qemu-action`, `docker/setup-buildx-action`, `docker/login-action`（GHCR）, `docker/build-push-action`
  - タグ: `:latest`, `:<Version>`, `:<tag>`（例 `v1.6.1`）
  - ジョブ権限: `packages: write`

**完了条件**: `docker pull ghcr.io/<owner>/<repo>:latest` → `docker run --rm -v "$PWD:/repo:ro" ... /repo` で動作する（`<owner>/<repo>` は小文字の GitHub リポジトリパス）。

---

### フェーズ 5 — mise — 見送り

**見送り理由**: mise registry への登録にはツールとしての実績が必要であり、現時点では登録できない。十分な利用実績が得られた段階で再検討する。

---

### フェーズ 6 — aqua — 見送り

**見送り理由**: aqua-registry への登録にはツールとしての実績が必要であり、現時点では登録できない。十分な利用実績が得られた段階で再検討する。

---

### フェーズ 7 — Winget — 見送り

**見送り理由**: `microsoft/winget-pkgs` リポジトリへの PR には審査があり、ツールとしての実績が不足している現時点では通らない可能性が高い。Scoop で Windows ユーザーをカバーできるため、十分な利用実績が得られた段階で再検討する。

---

### フェーズ 8 — GitHub Action — 完了

**WHY**: GitHub Actions ワークフロー内で seiton を直接ステップとして使えると利便性が高い。本ツールの主用途が GitHub Actions YAML の lint であるため、CI で走らせるニーズは高い。

**方針: 別リポジトリ (`guitarrapc/setup-seiton`) で管理する。**

同一リポジトリに `action.yml` を置く案もあるが、以下の理由から別リポとする:

- **タグ衝突の回避**: CLI は固定 semver タグ (`v1.6.1`) でリリースするが、Action の慣例は floating major タグ (`v1`) を最新 `v1.x.x` に追従させる。同一リポでは両タグ体系が干渉しリリースフローが複雑化する。
- **チェックアウトの軽量化**: `uses:` で参照するとリポジトリ全体がチェックアウトされる。CLI ソースコードを含むリポは不必要に大きい。
- **seiton 自身との混乱回避**: seiton は `action.yml` を lint するツールなので、ルートに実際の `action.yml` があると開発時に紛らわしい。
- **業界標準**: ツール系 Action の一般的なパターン（`reviewdog/action-*` 等）と合致する。

#### 8-1. setup-seiton リポジトリ

- [`guitarrapc/setup-seiton`](https://github.com/guitarrapc/setup-seiton) リポジトリを作成・公開済み。
- Node.js action として実装:
  - GitHub Releases から該当 OS/アーキテクチャの seiton バイナリを取得。
  - インストール先を `PATH` に追加。
- 入力パラメータ:
  - `seiton-version`: インストールするバージョン（デフォルト `latest`）。
  - `github-token`: Releases API 用トークン（デフォルト `${{ github.token }}`）。
- 出力:
  - `seiton-version`: インストールされたバージョン。
  - `seiton-path`: バイナリを含む `PATH` 追加ディレクトリ。
- タグ運用: リリース時に `v1.6.1` タグを打ち、`v1` floating tag を追従させる。

#### 8-2. リリース連動

- seiton 本体のリリース時に setup-seiton 側のデフォルトバージョン（`latest` 解決先）が自動的に追従する（Action 側で latest を解決）。

#### 8-3. ドキュメント

- `docs/installation.md` に GitHub Actions セクションを追加。
- `docs/usage.md` に GitHub Actions での利用例を追記。

**完了条件**: ワークフロー内で `uses: guitarrapc/setup-seiton@v1` として利用できる。

---

### フェーズ 9 — dotnet tool (NuGet) — 完了

**WHY**: .NET SDK を持つ開発者や CI 環境では `dnx seiton`（インストール不要）または `dotnet tool install -g seiton` が最も手軽。`dnx` があればローカルでも CI でも専用の導入手順（`setup-seiton` など）が要らない。NuGet は自己申請で審査不要のため、mise/aqua/winget と異なり即座に公開できる。

#### 9-1. パッケージ方式（実装済み）

**RID 別の NativeAOT tool パッケージ**（.NET 10 SDK の `ToolPackageRuntimeIdentifiers`）とする。`seiton` は対応表だけを持ち、SDK が環境に合うパッケージを選ぶ。

| パッケージ | 中身 |
|---|---|
| `seiton` | RID とパッケージの対応表 |
| `seiton.{linux,linux-musl,win,osx}-{x64,arm64}` | NativeAOT バイナリ（リリースアーカイブと同じビルド） |
| `seiton.any` | 上記以外の環境向け。framework-dependent |

- AOT にすることで起動が速く、利用者の .NET ランタイムのバージョンに左右されない。当初は framework-dependent の単一パッケージで実装したが、公開前に切り替えた。
- **musl 用パッケージは必須。** RID グラフ上 `linux-musl-x64` は `linux-x64` に解決されるため、musl 用がないと Alpine では `any` ではなく glibc 用バイナリが選ばれ、起動しない。

#### 9-2. 実測で判明した制約

- **`seiton.any` は `PublishAot` を無効にして pack する。** 有効のままだと、SDK 10 では `runtimeconfig.json` が「pack した SDK が知る最新パッチ」（例 10.0.15）を要求し、それより古いパッチの環境では起動できない。
- **`seiton.any` には `RollForward=Major` が必須。** .NET 11 SDK だけの環境では net10.0 の tool が起動しない。
- **AOT パッケージは OS をまたいで作れない。** RID ごとに対応する OS で pack し、最後に揃える。
- **RID なしの `dotnet pack` は SDK 10 と 11 で動作が違う。** SDK 10 は `seiton` だけを作る。SDK 11 はホストでビルドできる RID も pack しようとし、restore にその RID がないため `NETSDK1047` で失敗する。`RuntimeIdentifiers` を足せば通るが、ランナーの glibc でリンクしたパッケージが混ざる。そのため RID なしのときだけ `CreateRidSpecificToolPackages=false` にする。CI の `dotnet-version: 10.0` は SDK を固定せず、ランナーにある SDK 11 が使われる。
- **直接 push せず、ステージしてからまとめて公開する。** 直接 push では `seiton` が最初になり、途中で失敗すると未公開のパッケージを参照する。nuget.org は push 後に検証するため、順序を付けても公開順は保証されない。ステージングなら 10 パッケージを 1 つのグループとして同時に公開できる。
- **Windows の `dnx.cmd` は終了コードを失うことがある。** SDK 10.0.3xx / 10.0.4xx のシムは `endlocal` で終わるため、lint 違反があっても 0 を返す（11.0.1xx では修正済み、Linux / macOS のシムは該当しない）。seiton 側では直せないので、`dotnet tool exec` をドキュメントで案内する。
- **RID 別パッケージのフォルダーは `tools/any/<rid>` ではなく `tools/net10.0/<rid>` にする。** SDK は AOT tool を `tools/any/<rid>` に pack するが、`dotnet tool install` はこのフォルダー名をフレームワークとして読み、`any` を古い .NET とみなす。その結果、arm64 の macOS / Windows では使われない x64 の apphost（`microsoft.netcore.app.host.{osx,win}-x64`、約 5.5 MB）をパッケージソースから取得し、ソースになければ install が失敗する。SDK 10 / 11 とも同じ。`dnx`、`dotnet tool exec`、ローカルマニフェストは該当しない。
- `dnx` は `--help` / `--version` / `-v` を自分のオプションとして解釈する。seiton のオプションは `--` の後に置く。

#### 9-3. 検証

- [scripts/test-dotnet-tool-package.sh](../../scripts/test-dotnet-tool-package.sh): ローカルフィードから install し、その環境の RID のパッケージが選ばれること、中身がバイナリだけであること、`dnx` / `dotnet tool exec` の終了コードを検証する。Linux は下限のコンテナ内でも実行する。
- [scripts/check-dotnet-tool-packages.sh](../../scripts/check-dotnet-tool-packages.sh): `seiton` が参照するパッケージが過不足なく揃っていること、`seiton.any` が動くことを検証する。

#### 9-4. リリース自動化（実装済み）

release workflow の `nuget-stage` ジョブが、Trusted Publishing（OIDC、`NuGet/login`）で得た一時キーを使い、全パッケージを `dotnet package stage push` でステージング グループ `seiton-<version>` に入れる。長期 API キーは使わない。`dotnet package stage` は SDK 11 が必要なため、このジョブだけ SDK 11 を使う。`release` ジョブの後に動くが、Draft Release の Publish は待たない。

リリースごとにメンテナが行うこと: nuget.org の Packages 画面で、グループ `seiton-<version>` を公開（promote）する。ジョブのサマリーに手順が出る。

前提（設定済み）: nuget.org の Trusted Publishing ポリシー（repository `guitarrapc/seiton`、workflow `release.yaml`）と、secret `SYNCED_NUGET_USER`（nuget.org のプロフィール名）。

**完了条件**: `dnx seiton version` と `dotnet tool install -g seiton` が nuget.org のパッケージで動作する。v1.9.0 で nuget.org に公開済み。

---

### フェーズ 10 — 対応プラットフォームの下限 — 完了

**WHY**: リンカーは glibc の各シンボルを、リンク時の glibc が持つ最新バージョンに結び付ける。新しいディストリビューションでリンクすると古い環境で起動しない。glibc 2.41 でリンクした seiton は `GLIBC_2.34` を要求し、AlmaLinux 8 と Debian 11 で起動しなかった。呼び出し側のコードでは直せず、古い glibc でリンクするしかない。

| プラットフォーム | 下限 | 担保する方法 |
|---|---|---|
| Linux (glibc) | glibc 2.28 | AlmaLinux 8 でリンク（RHEL 8 は .NET 10 が対応する最古のディストリビューション） |
| Linux (musl) | musl 1.2.3 | Alpine 3.17 でリンク（.NET 10 が対応する最古の musl） |
| macOS | macOS 12.0 | NativeAOT の既定。バイナリの `minos` を検査 |

- ビルドは [native-build.yaml](../workflows/native-build.yaml) に一本化し、build workflow（PR）と release workflow の両方から呼ぶ。リリースだけで使う手順があると、タグを打つまで壊れたことに気付けない。
- [scripts/publish-linux.sh](../../scripts/publish-linux.sh) がコンテナ内で publish / pack / 検証する。コンテナはホストと同じアーキテクチャに限る（.NET は QEMU をサポートしない）。
- [scripts/check-binary-floor.sh](../../scripts/check-binary-floor.sh) が、要求する glibc のバージョン、リンクするライブラリ、macOS の `minos` を検査する。AlmaLinux 8 でリンクした x64 バイナリの要求は `GLIBC_2.17` まで下がった。
- macOS 12.0 は宣言の検査だけで、実行はしていない。GitHub-hosted runner で最も古い macOS 15 で、macOS 26 でビルドしたバイナリを実行する。

---

## フェーズ間の依存関係

```
フェーズ 0 (download.sh) ← 廃止（setup-seiton に置き換え）
フェーズ 1 (docs / アセット名)
  ├── フェーズ 2 (Homebrew) ← 独立（完了）
  ├── フェーズ 3 (Scoop)    ← 独立（完了）
  ├── フェーズ 4 (Docker)   ← 独立（完了）
  ├── フェーズ 5 (mise)     ← 見送り
  ├── フェーズ 6 (aqua)     ← 見送り
  ├── フェーズ 7 (Winget)   ← 見送り
  ├── フェーズ 8 (GitHub Action) ← 完了（別リポ setup-seiton）
  ├── フェーズ 9 (dotnet tool) ← 独立（完了）
  └── フェーズ 10 (下限) ← 9 と共通のビルド（完了）
```

フェーズ 2〜8 は互いに独立しており、並行して進められる。

## リスクと考慮事項

| リスク | 影響 | 対策 |
|--------|------|------|
| Homebrew Formula のアーキテクチャ分岐の複雑さ | macOS x64/arm64、Linux x64/arm64 の 4 パターン | `Hardware::CPU` ガードで分岐する標準パターンを採用 |
| Docker マルチアーキ manifest のビルド時間 | CI 時間増加 | publish ジョブのバイナリを流用し、Docker ビルド自体は COPY のみで高速 |
| リリースアセット名変更の可能性 | 全チャネルの URL が壊れる | アセット名を変更する場合はすべてのチャネル（Formula, bucket, docs, 利用例 YAML）を同時更新する |
| mise / aqua / Winget 登録の前提条件 | 利用実績がないと審査・登録が通らない | 十分な実績を得た段階で再検討。それまでは setup-seiton / Homebrew / Scoop / Docker でカバー |
