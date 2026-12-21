#!/usr/bin/env bash
# Runs the Avalonia headless test assembly in parallel processes, sharded by test class.
# xUnit's Avalonia headless runner serializes tests on one UI session per process, so
# process-level sharding is the only way to use multiple CPU cores.
set -euo pipefail

ASSEMBLY="${1:?usage: run-app-tests.sh <DnSpy.App.Tests.dll> [shards]}"
SHARDS="${2:-${DNSPY_APP_TEST_SHARDS:-$(nproc 2>/dev/null || echo 4)}}"
if [[ "$SHARDS" -gt 4 ]]; then SHARDS=4; fi
if [[ "$SHARDS" -lt 1 ]]; then SHARDS=1; fi

if [[ "$SHARDS" -eq 1 ]]; then
	exec dotnet "$ASSEMBLY" -noColor
fi

mapfile -t CLASSES < <(dotnet "$ASSEMBLY" -list classes | tail -n +3 | sed '/^[[:space:]]*$/d')
if [[ "${#CLASSES[@]}" -eq 0 ]]; then
	echo "No test classes found in $ASSEMBLY" >&2
	exit 1
fi

declare -A COUNTS
while IFS= read -r method; do
	[[ -z "$method" ]] && continue
	class="${method%.*}"
	COUNTS["$class"]=$(( ${COUNTS["$class"]:-0} + 1 ))
done < <(dotnet "$ASSEMBLY" -list methods | tail -n +3 | sed '/^[[:space:]]*$/d')

# Greedy balance classes by discovered method count (largest first into least-loaded shard).
mapfile -t SORTED < <(
	for class in "${CLASSES[@]}"; do
		printf '%s %s\n' "${COUNTS["$class"]:-0}" "$class"
	done | sort -k1,1nr -k2,2
)

declare -a LOADS SHARD_ARGS
for ((i = 0; i < SHARDS; i++)); do
	LOADS[$i]=0
	SHARD_ARGS[$i]=""
done
for line in "${SORTED[@]}"; do
	read -r count class <<<"$line"
	best=0
	for ((i = 1; i < SHARDS; i++)); do
		if (( LOADS[i] < LOADS[best] )); then best=$i; fi
	done
	LOADS[$best]=$(( LOADS[$best] + count ))
	SHARD_ARGS[$best]+=" -class \"$class\""
done

LOGDIR="$(mktemp -d "${TMPDIR:-/tmp}/dnspy-app-test-shards.XXXXXX")"
cleanup() { rm -rf "$LOGDIR"; }
trap cleanup EXIT

echo "==> Running headless UI tests in $SHARDS parallel shards"
PIDS=()
for ((i = 0; i < SHARDS; i++)); do
	eval "dotnet \"\$ASSEMBLY\" -noColor ${SHARD_ARGS[$i]}" >"$LOGDIR/shard$i.log" 2>&1 &
	PIDS[$i]=$!
done

FAILED=0
for ((i = 0; i < SHARDS; i++)); do
	if wait "${PIDS[$i]}"; then
		status=0
	else
		status=$?
	fi
	cat "$LOGDIR/shard$i.log"
	if [[ "$status" != "0" ]]; then
		echo "App test shard $i failed (exit $status)" >&2
		FAILED=1
	fi
done
exit "$FAILED"
