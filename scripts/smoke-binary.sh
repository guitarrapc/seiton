#!/usr/bin/env bash
# Runs a published seiton and checks its version and exit codes. Needs only bash and coreutils.
# Usage: smoke-binary.sh <command> [arguments...]
#   smoke-binary.sh publish/seiton
#   smoke-binary.sh dotnet tool exec --yes seiton --
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "${ROOT}/Directory.Build.props")"
[ $# -gt 0 ] || { echo "usage: $0 <command> [arguments...]" >&2; exit 2; }
# The checks run outside the repository, so a relative path to the binary must be resolved first.
COMMAND=("$@")
if [ -f "$1" ]; then
  COMMAND[0]="$(cd "$(dirname "$1")" && pwd)/$(basename "$1")"
fi
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
# Keep the findings of ng.yaml out of the job summary.
unset GITHUB_STEP_SUMMARY

fail() { echo "smoke-binary: $*" >&2; exit 1; }
expect_exit() {
  local expected="$1" actual=0
  shift
  "${COMMAND[@]}" "$@" >"${WORK}/out" 2>&1 || actual=$?
  [ "$actual" -eq "$expected" ] || { cat "${WORK}/out" >&2; fail "expected exit code ${expected} but got ${actual}: ${COMMAND[*]} $*"; }
}

cd "$WORK"
cat > ok.yaml <<'YAML'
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

expect_exit 0 version
tr -d '\r' < out | grep -qx "seiton ${VERSION}" || { cat out >&2; fail "unexpected version output"; }
expect_exit 0 ok.yaml
expect_exit 1 ng.yaml

echo "smoke-binary: OK (${COMMAND[*]})"
