#!/usr/bin/env bash
# Build and exercise the same single-platform image that the release job tags and pushes.
set -euo pipefail

case "$(uname -m)" in
    x86_64) arch=x64; docker_arch=amd64 ;;
    aarch64|arm64) arch=arm64; docker_arch=arm64 ;;
    *) echo "Expected a Linux x64 or ARM64 builder." >&2; exit 1 ;;
esac
[[ "$arch" == "$1" ]] || { echo "Expected a native $1 runner, got $arch." >&2; exit 1; }

# The Compose init-data step needs sh and chown. Use the full runtime-deps
# variant, which includes those tools and ICU without bundling CoreCLR.
image="local/skillserver:native-$arch"
dotnet publish src/SkillServer/SkillServer.csproj -c Release -r "linux-$arch" -t:PublishContainer \
    -p:PublishAot=true -p:DebugType=none -p:NativeDebugSymbols=false \
    -p:ContainerBaseImage=mcr.microsoft.com/dotnet/runtime-deps:11.0 \
    -p:ContainerRuntimeIdentifiers= -p:ContainerRuntimeIdentifier="linux-$arch" \
    -p:ContainerRepository=local/skillserver -p:ContainerImageTags="native-$arch"

[[ "$(docker image inspect "$image" --format '{{.Architecture}}')" == "$docker_arch" ]]
cid=$(docker run -d -p 127.0.0.1::8080 --tmpfs /data:uid=1654,gid=1654 \
    -e SKILLSERVER__DATAPATH=/data -e ASPNETCORE_URLS=http://+:8080 "$image")
trap 'docker rm -f "$cid" >/dev/null' EXIT
port=$(docker port "$cid" 8080/tcp | cut -d: -f2)
base="http://127.0.0.1:$port"
curl --retry 12 --retry-delay 1 --retry-all-errors --max-time 5 -fsS "$base/health" | jq -e '.status == "healthy"'
curl -fsS "$base/api/v1/info" | jq -e '.version'
docker exec "$cid" sh -ec '
    test "$(id -u)" = 1654
    test "$(readlink /proc/1/exe)" = /app/SkillServer
    test -s /data/skills.db
    test ! -e /app/SkillServer.dll
    test ! -e /usr/share/dotnet/dotnet
    test -r /proc/1/maps
    if grep -q libcoreclr /proc/1/maps; then exit 1; fi
'
echo "Verified Native AOT on linux/$docker_arch, including non-root startup and SQLite migrations."
