#!/usr/bin/env bash
# Publishes seiton as a NativeAOT binary and packs its dotnet tool package for a Linux runtime identifier, inside a
# container that has the oldest C library the release supports. Both are checked in that same container:
#
#   linux-x64, linux-arm64             AlmaLinux 8, glibc 2.28: RHEL 8 is the oldest distribution .NET 10 supports
#   linux-musl-x64, linux-musl-arm64   Alpine 3.17, musl 1.2.3: the oldest musl .NET 10 supports
#
# The linker binds each glibc symbol to the newest version that the glibc it links against has. Linked on a newer
# distribution, the binary needs GLIBC_2.34 and does not start on RHEL 8 or Debian 11. Linked against the oldest glibc,
# every symbol binds to a version that glibc already has.
#
# The container is of the host's own architecture, never emulated. Files go in and out with `docker cp`, so the build
# needs no bind mount and the output is owned by the caller.
#
# Usage: publish-linux.sh <rid> <publish-dir> <nupkg-dir>
#   <publish-dir>  receives seiton
#   <nupkg-dir>    receives seiton.<rid>.<version>.nupkg
set -euo pipefail

usage="Usage: publish-linux.sh <linux-x64|linux-arm64|linux-musl-x64|linux-musl-arm64> <publish-dir> <nupkg-dir>"
rid="${1:?$usage}"
publish_dir="${2:?$usage}"
nupkg_dir="${3:?$usage}"
root="$(cd "$(dirname "$0")/.." && pwd)"

glibc_image="almalinux:8@sha256:2d0f2eb2a83cc09dbc2eb92fade4dbe8f709628149e81aa00aec70630406603b"
musl_image="alpine:3.17@sha256:8fc3dacfb6d69da8d44e42390de777e48577085db99aa4e4af35f483eb08b989"

fail() {
  echo "publish-linux: $*" >&2
  exit 1
}

# Each setup installs clang for the NativeAOT link, binutils for readelf, and what dotnet-install.sh, the SDK, and the
# check scripts need.
case "$rid" in
  linux-x64 | linux-arm64)
    image="$glibc_image"
    setup="dnf install -y -q clang binutils tar gzip findutils"
    ;;
  linux-musl-x64 | linux-musl-arm64)
    image="$musl_image"
    setup="apk add --no-cache -q bash curl ca-certificates libgcc libstdc++ libintl krb5-libs libssl3 zlib clang build-base binutils"
    ;;
  *)
    fail "unsupported runtime identifier: $rid"
    ;;
esac

daemon_arch="$(docker version --format '{{.Server.Arch}}')"
case "$rid:$daemon_arch" in
  *-x64:amd64 | *-arm64:arm64) ;;
  *) fail "$rid must be built on a Docker host of its own architecture, not under emulation (this one is $daemon_arch)" ;;
esac

stage="$(mktemp -d)"
cid=""
cleanup() {
  [[ -n "$cid" ]] && docker rm -f "$cid" >/dev/null 2>&1 || true
  rm -rf "$stage"
}
trap cleanup EXIT

# The host's bin and obj folders stay out: their restore files name the host's paths.
(
  cd "$root"
  cp Directory.Build.props Directory.Packages.props global.json README.md .editorconfig "$stage/"
  tar -cf - --exclude=bin --exclude=obj src/Seiton src/Seiton.Core scripts | tar -xf - -C "$stage"
)

# Fetch the installer with the host's current curl, rather than AlmaLinux 8's curl 7.61.
# Use the distribution URL directly: requests via dot.net returned empty replies repeatedly in CI.
curl -sSfL --retry 4 --retry-all-errors --connect-timeout 30 --max-time 120 --retry-max-time 300 \
  https://builds.dotnet.microsoft.com/dotnet/scripts/v1/dotnet-install.sh -o "$stage/dotnet-install.sh"

# The pack reuses the native binary of the publish, which cmp confirms.
cid="$(docker create "$image" sh -c "
  set -e
  $setup
  bash /src/dotnet-install.sh --channel 10.0 --install-dir /usr/share/dotnet
  export PATH=/usr/share/dotnet:\$PATH DOTNET_ROOT=/usr/share/dotnet DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
  export DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
  cd /src
  dotnet publish src/Seiton/Seiton.csproj -c Release -r '$rid' -o /out/publish -p:CopyOutputSymbolsToPublishDirectory=false -p:DebugType=none
  bash scripts/check-binary-floor.sh '$rid' /out/publish/seiton
  bash scripts/smoke-binary.sh /out/publish/seiton
  dotnet pack src/Seiton/Seiton.csproj -c Release -r '$rid' -o /out/nupkg -p:CopyOutputSymbolsToPublishDirectory=false -p:DebugType=none
  cmp /out/publish/seiton src/Seiton/bin/Release/net10.0/'$rid'/publish/seiton
  mkdir /feed
  cp /out/nupkg/*.nupkg /feed/
  dotnet pack src/Seiton/Seiton.csproj -c Release -o /feed
  bash scripts/test-dotnet-tool-package.sh /feed '$rid'
")"
docker cp "$stage/." "$cid:/src"
docker start -a "$cid"

mkdir -p "$publish_dir" "$nupkg_dir"
docker cp "$cid:/out/publish/seiton" "$publish_dir/seiton"
docker cp "$cid:/out/nupkg/." "$nupkg_dir"
echo "Published $rid to $publish_dir and $nupkg_dir"
