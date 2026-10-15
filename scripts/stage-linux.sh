#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
configuration="${1:-Release}"
for app in Dragonet.Headless; do
  for plugin in Dragonet.Codec.Raw Dragonet.Transport.Udp Dragonet.Input.Test Dragonet.Codec.FFmpeg Dragonet.Codec.Native; do
    src="src/$plugin/bin/$configuration/net10.0"
    dest="src/$app/bin/$configuration/net10.0/plugins/$plugin"
    mkdir -p "$dest"
    cp "$src"/*.dll "$src"/*.deps.json "$dest/"
  done
done
