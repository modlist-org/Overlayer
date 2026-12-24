#!/usr/bin/env bash
# Builds overlayernative for every platform into zig-out/dist, laid out as in UserLibs. Needs zig 0.17.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"
rm -rf zig-out/dist
zig build dist --release=fast
find zig-out/dist -type f -exec ls -l {} +
