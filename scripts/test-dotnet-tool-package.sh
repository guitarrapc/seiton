#!/usr/bin/env bash
# Regression test: the packed dotnet tool installs and runs as a NativeAOT binary from a local feed (no network).
# Usage: test-dotnet-tool-package.sh <nupkg-dir> <rid>
#   <nupkg-dir>  directory containing seiton.<version>.nupkg and seiton.<rid>.<version>.nupkg
#   <rid>        runtime identifier of this machine, whose package the SDK must select
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
PKG_DIR="$(cd "${1:?usage: $0 <nupkg-dir> <rid>}" && pwd)"
RID="${2:?usage: $0 <nupkg-dir> <rid>}"
SMOKE="${ROOT}/scripts/smoke-binary.sh"
VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "${ROOT}/Directory.Build.props")"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

# A cached package with the same version would hide the one under test.
export NUGET_PACKAGES="${WORK}/packages"

fail() { echo "test-dotnet-tool-package: $*" >&2; exit 1; }

for id in seiton "seiton.${RID}"; do
  test -f "${PKG_DIR}/${id}.${VERSION}.nupkg" || fail "${id}.${VERSION}.nupkg not found in ${PKG_DIR}"
done

# Run outside the repository so that its global.json does not apply.
cd "$WORK"

# dotnet tool install
# The local feed must be enough: on arm64 macOS and Windows, the SDK requires an x64 apphost from the source when the
# package has tools/any/<rid> instead of tools/<tfm>/<rid>.
dotnet tool install seiton --version "$VERSION" --tool-path tool --source "$PKG_DIR"
case "$RID" in
  win-*) SHIM="tool/seiton.cmd" BINARY="seiton.exe" ;;
  *) SHIM="tool/seiton" BINARY="seiton" ;;
esac
bash "$SMOKE" "$SHIM"

# The package of this RID must be the one installed, and hold the NativeAOT binary without its symbols.
INSTALLED="$(find tool/.store -type d -path "*/tools/net*/${RID}")"
test -n "$INSTALLED" || { find tool/.store -type f >&2; fail "tools/<tfm>/${RID} is not installed"; }
FILES="$(cd "$INSTALLED" && find . -type f ! -name DotnetToolSettings.xml)"
test "$FILES" = "./${BINARY}" || fail "seiton.${RID} must hold only ${BINARY}, but holds: ${FILES}"

# dotnet tool exec / dnx
bash "$SMOKE" dotnet tool exec --yes --source "$PKG_DIR" "seiton@${VERSION}" --
# The dnx.cmd of some SDKs loses the exit code of the tool (.github/docs/plan_installation.md).
case "$RID" in
  win-*) ;;
  *) bash "$SMOKE" dnx --yes --source "$PKG_DIR" "seiton@${VERSION}" -- ;;
esac

echo "test-dotnet-tool-package: OK (${RID})"
