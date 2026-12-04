#!/usr/bin/env sh
# T-CRE-15 (Console U4: Compare): run the Compare view's checks and write "pass" or "fail" to a result file.
#
# Usage:
#   tests/run-compare-check.sh [result-file]
#
# The result file defaults to tests/Creatura.Operator.Tests/bin/compare-check-result.txt (under bin/, which git
# ignores). The script exits non-zero when the tests fail, so a caller that only checks the exit code still sees the
# outcome; the file lets a check record it either way.
set -u

root=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
result=${1:-"$root/tests/Creatura.Operator.Tests/bin/compare-check-result.txt"}
mkdir -p "$(dirname -- "$result")"

if dotnet test "$root/tests/Creatura.Operator.Tests/Creatura.Operator.Tests.csproj" \
    --filter "FullyQualifiedName~CompareTests" --logger "console;verbosity=minimal"; then
    printf 'pass\n' > "$result"
else
    printf 'fail\n' > "$result"
    exit 1
fi
