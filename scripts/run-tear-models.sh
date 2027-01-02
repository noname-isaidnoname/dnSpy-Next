#!/usr/bin/env bash
# Runs the Tear model tests in tests/tear against the real headless Avalonia CodeView.
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
dotnet build "$ROOT/tests/DnSpy.App.TearHost/DnSpy.App.TearHost.csproj" -c Debug --nologo -v q
dotnet build "$ROOT/src/DnSpy.Cli/DnSpy.Cli.csproj" -c Debug --nologo -v q
dotnet build "$ROOT/tests/DnSpy.Cli.TearHost/DnSpy.Cli.TearHost.csproj" -c Debug --nologo -v q
cd "$ROOT/tests/tear"
# Models run concurrently in separate processes; keep the host-call timeout above the default 10s
# so a brief CPU/GC spike in one Avalonia TearHost does not fail an otherwise healthy model.
export TEAR_CALL_TIMEOUT_MS="${TEAR_CALL_TIMEOUT_MS:-30000}"
export TEAR_OPEN_TIMEOUT_MS="${TEAR_OPEN_TIMEOUT_MS:-30000}"
# Models under tests/tear (including search-panel-refresh and toolwindow-layout-drag) are
# auto-discovered by `tear test`; set TEAR_MODELS to run a focused subset.
# shellcheck disable=SC2086
# Default to a fast pass (~2 min for all 34 models); set TEAR_RUNS=80 for exhaustive stress.
exec "${TEAR_CLI:-./node_modules/.bin/tear}" test ${TEAR_MODELS:-} --runs "${TEAR_RUNS:-5}"
