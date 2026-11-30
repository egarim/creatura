#!/usr/bin/env bash
# V2 (docs/reading-one-spirit-one-vessel.md): one spirit, two vessels. Runs the sample that carries a cell's home from
# one vessel to another — as a backup restored on another machine would be — and checks that the creatura id, the two
# stays and the open claim survive the move: a move is a new stay, not a new agent.
#
#   tools/try-one-spirit.sh            (seconds: it builds one sample and runs it in a temporary home)
set -euo pipefail

root="$(cd "$(dirname "$0")/.." && pwd)"
output="$(dotnet run --project "$root/samples/VesselMove" -c Release --nologo -v quiet)"
printf '%s\n' "$output"

grep -q "^V2 holds" <<<"$output" || { echo "V2 failed: the move lost the creatura, the stays, the path or the claim"; exit 1; }
