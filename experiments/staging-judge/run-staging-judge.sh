#!/usr/bin/env bash
# The staging progress judge, the whole run, on ubuntu-box (experiments/staging-judge/README.md).
#   experiments/staging-judge/run-staging-judge.sh [judge.mjs options]      # in the background: nohup, log in state/
#   experiments/staging-judge/run-staging-judge.sh --foreground [options]   # in this shell
# Publishes the creatura CLI once per commit into state/cli, loads the DeepSeek key from the box's env file (never
# printed), and runs judge.mjs. No cron here: the owner schedules it.
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$HERE/../.." && pwd)"
STATE="$HERE/state"
mkdir -p "$STATE"

if [[ "${1:-}" != "--foreground" ]]; then
  log="$STATE/run-$(date -u +%Y%m%d-%H%M%S).log"
  nohup "$0" --foreground "$@" >"$log" 2>&1 &
  echo "staging-judge: started in the background (pid $!), log: $log"
  exit 0
fi
shift

# The keys: DeepSeek from the box's gateway env file; the optional GPT judge from an env file of its own, if present.
if [[ -z "${DEEPSEEK_API_KEY:-}" && -f "$HOME/.config/deepseek-gateway/env" ]]; then
  set -a; . "$HOME/.config/deepseek-gateway/env"; set +a; unset PORT
fi
if [[ -f "$HOME/.config/staging-judge/env" ]]; then set -a; . "$HOME/.config/staging-judge/env"; set +a; fi

# The CLI, published once per commit (and again when src/ has uncommitted changes).
commit="$(git -C "$ROOT" rev-parse --short HEAD)$(git -C "$ROOT" diff --quiet HEAD -- src || echo "-dirty-$(git -C "$ROOT" diff HEAD -- src | md5sum | cut -c1-8)")"
if [[ ! -f "$STATE/cli/.commit" || "$(cat "$STATE/cli/.commit")" != "$commit" ]]; then
  echo "staging-judge: publishing the creatura CLI at $commit"
  dotnet publish "$ROOT/src/Creatura.Cli" -c Release -o "$STATE/cli" -v q --nologo >/dev/null
  echo "$commit" >"$STATE/cli/.commit"
fi

export STAGING_JUDGE_CLI_DIR="$STATE/cli"
exec node "$HERE/judge.mjs" "$@"
