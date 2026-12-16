#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
fixture=$(mktemp -d)
dotnet_path=$(command -v dotnet)
tests=Tests/bin/Release/net10.0/Tests.dll
tools=$("$dotnet_path" "$tests" --fixture-tools)
"$tools/ffmpeg" -loglevel error -f lavfi -i testsrc2=size=320x180:rate=24 -f lavfi -i sine \
  -t 2 -c:v libx264 -c:a aac "$fixture/demo.mp4"
python3 -m http.server 18381 --bind 127.0.0.1 --directory "$fixture" &
server=$!
trap 'kill "$server" 2>/dev/null || true; rm -rf "$fixture"' EXIT
sleep 1
kill -0 "$server"
PATH="" "$dotnet_path" "$tests" --media
