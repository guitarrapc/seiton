#!/usr/bin/env bash
# Checks the set of dotnet tool packages that a release pushes:
#   - every package that seiton.<version>.nupkg refers to exists, and no other package does
#   - the framework-dependent seiton.any runs, on any .NET 10 patch and on a newer major
# Usage: check-dotnet-tool-packages.sh <nupkg-dir>
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
PKG_DIR="$(cd "${1:?usage: $0 <nupkg-dir>}" && pwd)"
VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "${ROOT}/Directory.Build.props")"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
export NUGET_PACKAGES="${WORK}/packages"

fail() { echo "check-dotnet-tool-packages: $*" >&2; exit 1; }

POINTER="${PKG_DIR}/seiton.${VERSION}.nupkg"
test -f "$POINTER" || fail "seiton.${VERSION}.nupkg not found in ${PKG_DIR}"

unzip -p "$POINTER" tools/any/any/DotnetToolSettings.xml > "${WORK}/settings.xml"
{
  echo "seiton.${VERSION}.nupkg"
  sed -n 's:.*<RuntimeIdentifierPackage .*Id="\([^"]*\)".*:\1:p' "${WORK}/settings.xml" | sed "s:\$:.${VERSION}.nupkg:"
} | sort > "${WORK}/expected"
(cd "$PKG_DIR" && ls -- *.nupkg) | sort > "${WORK}/actual"
diff "${WORK}/expected" "${WORK}/actual" || fail "the packages differ from what seiton refers to (<: missing, >: unexpected)"

cd "$WORK"
dotnet tool install seiton.any --version "$VERSION" --tool-path tool --source "$PKG_DIR"
bash "${ROOT}/scripts/smoke-binary.sh" tool/seiton
RUNTIME_CONFIG="$(find tool/.store -name seiton.runtimeconfig.json)"
test -n "$RUNTIME_CONFIG" || fail "seiton.any is not framework-dependent"
grep -q '"version": "10.0.0"' "$RUNTIME_CONFIG" || { cat "$RUNTIME_CONFIG" >&2; fail "framework version must be 10.0.0"; }
grep -q '"rollForward": "Major"' "$RUNTIME_CONFIG" || { cat "$RUNTIME_CONFIG" >&2; fail "rollForward must be Major"; }

echo "check-dotnet-tool-packages: OK ($(wc -l < "${WORK}/actual" | tr -d ' ') packages)"
