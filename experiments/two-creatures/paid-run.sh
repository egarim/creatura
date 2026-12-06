#!/usr/bin/env bash
# One paid DD-MT run on Latin 1 r3, on any computer with Docker, Node 22 and the .NET 10 SDK (issue #47).
# Written 2026-12-06 because ubuntu-box's network failed three times in log #101; see docs/handover-latin1-r3.md.
#
#   experiments/two-creatures/paid-run.sh preflight     free: tools, images, network, the key's presence (no model call)
#   experiments/two-creatures/paid-run.sh run --go      PAID: one 45-minute run, USD 1 per creature at most. Only with joche's go.
#   experiments/two-creatures/paid-run.sh clean [run]   removes state/<run> (or every leftover state/*) without sudo
#
# The DeepSeek key is read from an environment variable BY NAME and never printed, logged or written to the record:
# TC_KEY_VAR names it (default: the first set of DEEPSEEK_API_KEY, deepseek, deep_seek_api). The runner passes it to
# the two creatures' environment only.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
cd "$here"

ARM=DD-MT
MINUTES=45
BUDGET=1          # USD per creature; the run stops each creature at this
CHECK_EVERY=300

say() { printf 'paid-run: %s\n' "$*"; }
die() { printf 'paid-run: %s\n' "$*" >&2; exit 1; }

key_var() {
  local v
  for v in ${TC_KEY_VAR:-} DEEPSEEK_API_KEY deepseek deep_seek_api; do
    if [ -n "${!v:-}" ]; then echo "$v"; return 0; fi
  done
  return 1
}

preflight() {
  local ok=1
  check() { if eval "$2" >/dev/null 2>&1; then say "ok    $1"; else say "MISSING $1${3:+ ($3)}"; ok=0; fi; }
  check "docker answers" "docker info"
  check "node 22 or later" "node -e 'process.exit(Number(process.versions.node.split(\".\")[0]) >= 22 ? 0 : 1)'"
  check "dotnet SDK (build.sh and the judge)" "dotnet --version" "or set TC_CREATURA to a built creatura CLI"
  check "ssh-keygen" "command -v ssh-keygen"
  check "images tc-world, tc-creature, tc-judge" "docker image inspect tc-world tc-creature tc-judge" "run experiments/two-creatures/build.sh"
  check "world's board speaks Latin 1 r3" "docker run --rm --entrypoint sh tc-world -c 'grep -q lang/v3.mjs /opt/world/board.mjs && test -f /opt/world/lang/v3.mjs'" "rebuild: experiments/two-creatures/build.sh"
  check "Docker Hub reachable (the creatures' app builds pull from it)" "docker pull -q node:22-bookworm-slim"
  check "DeepSeek API reachable" "curl -s -o /dev/null --max-time 15 https://api.deepseek.com/"
  local v
  if v=$(key_var); then
    say "ok    the key is in \$$v (value not shown)"
    # a free call: the model list. It proves the key and the route without spending anything.
    local code
    code=$(DS_KEY="${!v}" sh -c 'curl -s -o /dev/null -w "%{http_code}" --max-time 15 -H "Authorization: Bearer $DS_KEY" https://api.deepseek.com/models' || true)
    if [ "$code" = "200" ]; then say "ok    the key is accepted (GET /models, free)"; else say "MISSING a working key (GET /models answered ${code:-nothing})"; ok=0; fi
  else
    say "MISSING the key: set DEEPSEEK_API_KEY (or name another variable with TC_KEY_VAR)"; ok=0
  fi
  local left
  left=$(ls -d state/*/ 2>/dev/null | wc -l | tr -d ' ')
  [ "$left" = "0" ] || say "note  $left leftover state/ director(y/ies): run '$0 clean'"
  [ "$ok" = 1 ] && say "ready: '$0 run --go' starts the paid run (only with joche's go)" || die "not ready"
}

run() {
  [ "${1:-}" = "--go" ] || die "a paid run needs joche's go; then: $0 run --go"
  local v
  v=$(key_var) || die "no key: set DEEPSEEK_API_KEY (or TC_KEY_VAR=<variable name>)"
  say "arm $ARM, deepseek,deepseek, $MINUTES min, USD $BUDGET per creature at most, key from \$$v"
  # the key goes to the runner's environment only, under the name it reads; it is never on a command line
  DEEPSEEK_API_KEY="${!v}" node runner/run.mjs --arm "$ARM" --agents deepseek,deepseek \
    --minutes "$MINUTES" --budget "$BUDGET" --check-every "$CHECK_EVERY" 2>&1 | tee "results/last-paid-run.log" || true
  clean
  say "record: the newest results/*-$ARM/ (summary.json, messages.en.md, digest.en.md, refused.jsonl)"
}

# The runner removes state/<run> itself; files a container wrote there as root (on a Linux Docker host) can stop it,
# which is why the old runs needed `sudo rm`. A container removes them instead, as root inside it, so no sudo is needed.
clean() {
  local target=${1:-}
  mkdir -p state
  if [ -n "$target" ]; then
    case "$target" in */*|.*|"") die "clean takes a run id from state/, like 2026-12-06T10-00-00-DD-MT" ;; esac
    [ -d "state/$target" ] || die "no state/$target"
  fi
  [ -z "$(ls -A state 2>/dev/null)" ] && { say "state/ is empty"; return 0; }
  docker run --rm -v "$here/state:/state" --entrypoint sh node:22-bookworm-slim -c \
    "if [ -n '$target' ]; then rm -rf '/state/$target'; else rm -rf /state/* /state/.[!.]* 2>/dev/null || true; fi"
  docker rm -f tc-world tc-creature-a tc-creature-b tc-door >/dev/null 2>&1 || true
  docker network rm tc-sandbox >/dev/null 2>&1 || true
  say "cleaned state/${target:-*} and any leftover machines"
}

mkdir -p results
case "${1:-}" in
  preflight) preflight ;;
  run) shift; run "$@" ;;
  clean) shift; clean "$@" ;;
  *) die "usage: $0 preflight | run --go | clean [run-id]" ;;
esac
