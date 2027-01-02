#!/usr/bin/env bash
# Runs the Avalonia headless test assembly in parallel processes, sharded by test class.
# xUnit's Avalonia headless runner serializes tests on one UI session per process, so
# process-level sharding is the only way to use multiple CPU cores.
#
# Environment knobs:
#   DNSPY_APP_TEST_SHARDS         number of shard processes (default: nproc, capped at 8)
#   DNSPY_APP_TEST_SHARD_TIMEOUT  seconds before a hung shard is killed (default 900, 0 disables)
#   DNSPY_APP_TEST_LONG_RUNNING   xUnit hung-test report threshold in seconds (default 120, 0 disables)
set -uo pipefail

ASSEMBLY="${1:?usage: run-app-tests.sh <DnSpy.App.Tests.dll> [shards]}"
MAX_SHARDS=$(( $(nproc 2>/dev/null || echo 4) * 2 ))
if [[ "$MAX_SHARDS" -gt 8 ]]; then MAX_SHARDS=8; fi
DEFAULT_SHARDS="$(nproc 2>/dev/null || echo 4)"
if [[ "$DEFAULT_SHARDS" -gt 8 ]]; then DEFAULT_SHARDS=8; fi
SHARDS="${2:-${DNSPY_APP_TEST_SHARDS:-$DEFAULT_SHARDS}}"
if [[ "$SHARDS" -gt "$MAX_SHARDS" ]]; then SHARDS=$MAX_SHARDS; fi
if [[ "$SHARDS" -lt 1 ]]; then SHARDS=1; fi
SHARD_TIMEOUT="${DNSPY_APP_TEST_SHARD_TIMEOUT:-900}"
LONG_RUNNING="${DNSPY_APP_TEST_LONG_RUNNING:-120}"

declare -A COUNTS
declare -A SEEN
CLASSES=()
while IFS= read -r method; do
	[[ -z "$method" ]] && continue
	class="${method%.*}"
	COUNTS["$class"]=$(( ${COUNTS["$class"]:-0} + 1 ))
	if [[ -z "${SEEN[$class]:-}" ]]; then
		SEEN["$class"]=1
		CLASSES+=("$class")
	fi
done < <(dotnet "$ASSEMBLY" -list methods | tail -n +3 | sed '/^[[:space:]]*$/d')
if [[ "${#CLASSES[@]}" -eq 0 ]]; then
	echo "No test classes found in $ASSEMBLY" >&2
	exit 1
fi

# Per-test cost weights measured from full-suite timing runs (rounded average seconds per
# test in the class). Greedy balancing with these keeps shard wall times within a few percent
# of each other; unlisted classes default to 1. Update the table when adding heavy UI suites.
declare -A CLASS_WEIGHTS=(
	[DnSpy.App.Tests.DebuggerCodeIntegrationTests]=9
	[DnSpy.App.Tests.DebuggerWindowTests]=9
	[DnSpy.App.Tests.DecompilerOptionSettingsTests]=9
	[DnSpy.App.Tests.LegacyWpfXamlCompatTests]=9
	[DnSpy.App.Tests.SettingsAndCompilerParityTests]=9
	[DnSpy.App.Tests.ShellParityP1Tests]=9
	[DnSpy.App.Tests.BookmarksTests]=6
	[DnSpy.App.Tests.ExtendedDebuggerPaneTests]=6
	[DnSpy.App.Tests.MetadataDialogParityTests]=6
	[DnSpy.App.Tests.MetadataEditingTests]=6
	[DnSpy.App.Tests.SettingsParityP1Tests]=6
	[DnSpy.App.Tests.CodeSelectionTests]=4
	[DnSpy.App.Tests.CompletionParityP0Tests]=4
	[DnSpy.App.Tests.DebuggerParityTests]=4
	[DnSpy.App.Tests.EditCodeWindowTests]=4
	[DnSpy.App.Tests.LegacyExtensionParityTests]=4
	[DnSpy.App.Tests.LegacyRealOldUiTests]=4
	[DnSpy.App.Tests.PanelsParityTests]=4
	[DnSpy.App.Tests.SymbolNavigationSemanticTests]=4
	[DnSpy.App.Tests.VisualBasicAppTests]=4
	[DnSpy.App.Tests.CSharpCompletionUiTests]=3
	[DnSpy.App.Tests.CreateAssemblyAppTests]=3
	[DnSpy.App.Tests.DebuggerParity2Tests]=3
	[DnSpy.App.Tests.DecompilerBaselineOptionsAppTests]=3
	[DnSpy.App.Tests.EditCodeParityP0Tests]=3
	[DnSpy.App.Tests.ExportSaveDialogTests]=3
	[DnSpy.App.Tests.HexSearchParityTests]=3
	[DnSpy.App.Tests.HexViewTests]=3
	[DnSpy.App.Tests.LegacyRealOldExtensionTests]=3
	[DnSpy.App.Tests.MainWindowTests]=3
	[DnSpy.App.Tests.MetadataTableSorterParityTests]=3
	[DnSpy.App.Tests.ResourceBamlUiParityTests]=3
	[DnSpy.App.Tests.SaveResourcesParityAppTests]=3
	[DnSpy.App.Tests.SettingsWorkstreamParityTests]=3
	[DnSpy.App.Tests.TabGroupParityTests]=3
	[DnSpy.App.Tests.ViewerParityP0Tests]=3
	[DnSpy.App.Tests.CtrlClickNavigationTests]=2
	[DnSpy.App.Tests.DebuggerP0FeatureTests]=2
	[DnSpy.App.Tests.EditorViewerParityTests]=2
	[DnSpy.App.Tests.IlInstructionsDialogTests]=2
	[DnSpy.App.Tests.LegacyExtensionSettingsMigrationTests]=2
	[DnSpy.App.Tests.LocalizationCatalogTests]=2
	[DnSpy.App.Tests.LocalizationFollowupTests]=2
	[DnSpy.App.Tests.ShellParityP0Tests]=2
)
class_weight() {
	local class="$1"
	echo "${CLASS_WEIGHTS[$class]:-1}"
}

# Greedy balance classes by weighted test count (largest first into least-loaded shard).
mapfile -t SORTED < <(
	for class in "${CLASSES[@]}"; do
		count="${COUNTS["$class"]:-1}"
		weight=$(class_weight "$class")
		printf '%s %s\n' "$(( count * weight ))" "$class"
	done | sort -k1,1nr -k2,2
)

declare -a LOADS SHARD_CLASSES
for ((i = 0; i < SHARDS; i++)); do
	LOADS[$i]=0
	SHARD_CLASSES[$i]=""
done
for line in "${SORTED[@]}"; do
	read -r weight class <<<"$line"
	best=0
	for ((i = 1; i < SHARDS; i++)); do
		if (( LOADS[i] < LOADS[best] )); then best=$i; fi
	done
	LOADS[$best]=$(( LOADS[$best] + weight ))
	SHARD_CLASSES[$best]+="$class"$'\n'
done

shard_args() {
	local i="$1"
	REPLY_ARGS=(-noColor)
	if [[ "$LONG_RUNNING" != "0" ]]; then
		REPLY_ARGS+=(-longRunning "$LONG_RUNNING")
	fi
	while IFS= read -r class; do
		[[ -z "$class" ]] && continue
		REPLY_ARGS+=(-class "$class")
	done <<<"${SHARD_CLASSES[$i]}"
}

if [[ "$SHARDS" -eq 1 ]]; then
	echo "==> Running headless UI tests in 1 process"
	shard_args 0
	exec env DOTNET_TieredPGO=0 dotnet "$ASSEMBLY" "${REPLY_ARGS[@]}"
fi

LOGDIR="$(mktemp -d "${TMPDIR:-/tmp}/dnspy-app-test-shards.XXXXXX")"
cleanup() { rm -rf "$LOGDIR"; }
trap cleanup EXIT

echo "==> Running headless UI tests in $SHARDS parallel shards (timeout ${SHARD_TIMEOUT}s/shard)"
PIDS=()
declare -a OFFSETS DEADLINE
for ((i = 0; i < SHARDS; i++)); do
	shard_args "$i"
	# Each shard gets its own process group so a hung live-debugger child cannot outlive a
	# watchdog kill and hold the summary hostage.
	setsid env DOTNET_TieredPGO=0 dotnet "$ASSEMBLY" "${REPLY_ARGS[@]}" >"$LOGDIR/shard$i.log" 2>&1 &
	PIDS[$i]=$!
	OFFSETS[$i]=0
	DEADLINE[$i]=0
done

emit_new_lines() {
	local i="$1"
	local prefix="[shard $i] "
	local log="$LOGDIR/shard$i.log"
	[[ -f "$log" ]] || return 0
	local total
	total=$(wc -l <"$log" 2>/dev/null || echo 0)
	if (( total > OFFSETS[$i] )); then
		sed -n "$(( OFFSETS[$i] + 1 )),${total}p" "$log" | sed -u "s/^/$prefix/"
		OFFSETS[$i]=$total
	fi
}

# Monitor loop: stream prefixed per-shard output live and enforce the per-shard watchdog so a
# hung test is reported with its log instead of blocking the whole run forever.
while true; do
	alive=0
	now_ms=$(( $(date +%s%N) / 1000000 ))
	for ((i = 0; i < SHARDS; i++)); do
		pid="${PIDS[$i]}"
		[[ "$pid" == "0" || -z "$pid" ]] && continue
		state=$(ps -o stat= -p "$pid" 2>/dev/null | tr -d '[:space:]')
		if [[ -n "$state" && "$state" != Z* ]]; then
			alive=1
			if [[ "$SHARD_TIMEOUT" != "0" && "${DEADLINE[$i]}" == "0" ]]; then
				DEADLINE[$i]=$(( now_ms + SHARD_TIMEOUT * 1000 ))
			fi
			if [[ "${DEADLINE[$i]}" != "0" && "$now_ms" -ge "${DEADLINE[$i]}" ]]; then
				echo "[shard $i] TIMEOUT after ${SHARD_TIMEOUT}s — killing hung shard (pid $pid)" >&2
				kill -TERM -- "-$pid" 2>/dev/null || kill -TERM "$pid" 2>/dev/null
				sleep 2
				kill -KILL -- "-$pid" 2>/dev/null || kill -KILL "$pid" 2>/dev/null
				PIDS[$i]=0
			fi
		fi
		emit_new_lines "$i"
	done
	(( alive == 0 )) && break
	sleep 0.5
done

FAILED=0
for ((i = 0; i < SHARDS; i++)); do
	pid="${PIDS[$i]}"
	if [[ "$pid" == "0" || -z "$pid" ]]; then
		emit_new_lines "$i"
		echo "App test shard $i timed out (log above)" >&2
		FAILED=1
		continue
	fi
	if wait "$pid"; then
		status=0
	else
		status=$?
	fi
	emit_new_lines "$i"
	if [[ "$status" != "0" ]]; then
		echo "App test shard $i failed (exit $status)" >&2
		FAILED=1
	fi
done
exit "$FAILED"
