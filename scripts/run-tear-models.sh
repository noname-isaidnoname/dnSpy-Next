#!/usr/bin/env bash
# Runs the Tear model tests in tests/tear against the real headless Avalonia CodeView.
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
dotnet build "$ROOT/tests/DnSpy.App.TearHost/DnSpy.App.TearHost.csproj" -c Debug --nologo -v q
dotnet build "$ROOT/src/DnSpy.Cli/DnSpy.Cli.csproj" -c Debug --nologo -v q
dotnet build "$ROOT/tests/DnSpy.Cli.TearHost/DnSpy.Cli.TearHost.csproj" -c Debug --nologo -v q
cd "$ROOT/tests/tear"
exec "${TEAR_CLI:-./node_modules/.bin/tear}" test --runs "${TEAR_RUNS:-80}"
