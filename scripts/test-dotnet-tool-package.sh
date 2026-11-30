#!/usr/bin/env bash
# Regression test: the packed dotnet tool installs and runs from a local feed (no network).
# Usage: test-dotnet-tool-package.sh <directory containing seiton.<version>.nupkg>
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
PKG_DIR="$(cd "${1:?usage: $0 <nupkg-dir>}" && pwd)"
VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "${ROOT}/Directory.Build.props")"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

# A cached package with the same version would hide the one under test.
export NUGET_PACKAGES="${WORK}/packages"

fail() { echo "test-dotnet-tool-package: $*" >&2; exit 1; }
expect_exit() {
  local expected="$1" actual=0
  shift
  "$@" >"${WORK}/out" 2>&1 || actual=$?
  [ "$actual" -eq "$expected" ] || { cat "${WORK}/out" >&2; fail "expected exit code ${expected} but got ${actual}: $*"; }
}

test -f "${PKG_DIR}/seiton.${VERSION}.nupkg" || fail "seiton.${VERSION}.nupkg not found in ${PKG_DIR}"

# Run outside the repository so that its global.json does not apply.
cd "$WORK"
mkdir clean
cat > clean/ok.yaml <<'YAML'
on: push
permissions: {}
jobs:
  build:
    runs-on: ubuntu-24.04
    timeout-minutes: 5
    permissions: {}
    steps:
      - run: echo ok
YAML
cat > ng.yaml <<'YAML'
on: push
jobs:
  build:
    runs-on: ubuntu-latest
    steps:
      - run: echo ng
YAML

# dotnet tool install
dotnet tool install seiton --version "$VERSION" --tool-path tool --source "$PKG_DIR"
VERSION_OUTPUT="$(tool/seiton version)" || fail "seiton version failed"
grep -qx "seiton ${VERSION}" <<< "$VERSION_OUTPUT" || fail "unexpected version output: ${VERSION_OUTPUT}"
expect_exit 0 tool/seiton clean/ok.yaml
expect_exit 1 tool/seiton ng.yaml

# The package must run on any runtime patch, and on a newer major when .NET 10 is not installed.
RUNTIME_CONFIG="$(find tool/.store -name seiton.runtimeconfig.json)"
grep -q '"version": "10.0.0"' "$RUNTIME_CONFIG" || { cat "$RUNTIME_CONFIG" >&2; fail "framework version must be 10.0.0"; }
grep -q '"rollForward": "Major"' "$RUNTIME_CONFIG" || { cat "$RUNTIME_CONFIG" >&2; fail "rollForward must be Major"; }

# dnx / dotnet tool exec
for runner in "dnx" "dotnet tool exec"; do
  # shellcheck disable=SC2086
  expect_exit 0 $runner --yes --source "$PKG_DIR" "seiton@${VERSION}" -- clean/ok.yaml
  # shellcheck disable=SC2086
  expect_exit 1 $runner --yes --source "$PKG_DIR" "seiton@${VERSION}" -- ng.yaml
done

echo "test-dotnet-tool-package: OK"
