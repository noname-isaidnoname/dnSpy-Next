#!/usr/bin/env bash
# Builds, tests and publishes dnSpy Next (host RID by default; pass --runtime win-x64 to cross-publish for Windows).
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$ROOT"

detect_host_runtime() {
	local os arch rid_arch
	os="$(uname -s 2>/dev/null || echo Linux)"
	arch="$(uname -m 2>/dev/null || echo x86_64)"
	case "$arch" in
		aarch64|arm64) rid_arch="arm64" ;;
		*) rid_arch="x64" ;;
	esac
	case "$os" in
		MINGW*|MSYS*|CYGWIN*|Windows_NT) echo "win-$rid_arch" ;;
		*) echo "linux-$rid_arch" ;;
	esac
}

HOST_RUNTIME="$(detect_host_runtime)"
CONFIGURATION="Release"
SELF_CONTAINED=0
SELF_CONTAINED_EXPLICIT=0
RUN_TESTS=1
PUBLISH=1
RUNTIME="$HOST_RUNTIME"

usage() {
	cat <<'EOF'
Usage: ./build.sh [options]

Options:
  -c, --configuration <Debug|Release>  Build configuration (default: Release)
      --self-contained                 Publish self-contained binaries (automatic for cross-OS publish)
      --no-self-contained              Publish framework-dependent binaries (requires .NET 11 runtime)
      --framework-dependent            Alias for --no-self-contained
      --no-tests                       Skip the unit/headless UI test suites
      --no-publish                     Build and test, but skip publishing artifacts/dnspy
      --runtime <rid>                  Target runtime identifier for publish (default: host RID,
                                       e.g. linux-x64; use win-x64 to cross-publish for Windows)
  -h, --help                           Show this help
EOF
}

while [[ $# -gt 0 ]]; do
	case "$1" in
		-c|--configuration) CONFIGURATION="$2"; shift 2 ;;
		--self-contained) SELF_CONTAINED=1; SELF_CONTAINED_EXPLICIT=1; shift ;;
		--no-self-contained|--framework-dependent) SELF_CONTAINED=0; SELF_CONTAINED_EXPLICIT=1; shift ;;
		--no-tests) RUN_TESTS=0; shift ;;
		--no-publish) PUBLISH=0; shift ;;
		--runtime) RUNTIME="$2"; shift 2 ;;
		-h|--help) usage; exit 0 ;;
		*) echo "error: unknown option '$1'" >&2; usage >&2; exit 2 ;;
	esac
done

if [[ "$SELF_CONTAINED_EXPLICIT" == "0" && "$RUNTIME" != "$HOST_RUNTIME" ]]; then
	SELF_CONTAINED=1
	echo "==> Cross-publishing to $RUNTIME; enabling self-contained publish (pass --no-self-contained for framework-dependent output)"
fi

if [[ "$RUN_TESTS" == "1" || "$PUBLISH" == "0" ]]; then
	echo "==> Restoring solution ($CONFIGURATION)"
	dotnet restore dnSpy.slnx -v:minimal

	echo "==> Building solution"
	dotnet build dnSpy.slnx -c "$CONFIGURATION" --no-restore -v:minimal --nologo
fi

if [[ "$RUN_TESTS" == "1" ]]; then
	# Tests, TearHost and samples are excluded from the default solution build (see dnSpy.slnx),
	# so build the test projects and their sample fixtures explicitly here.
	TEST_PROJECTS=(
		tests/DnSpy.Core.Tests/DnSpy.Core.Tests.csproj
		tests/DnSpy.Extensions.Tests/DnSpy.Extensions.Tests.csproj
		tests/DnSpy.App.Tests/DnSpy.App.Tests.csproj
	)
	echo "==> Restoring test projects and sample fixtures"
	for project in "${TEST_PROJECTS[@]}"; do
		dotnet restore "$project" -v:minimal
	done
	echo "==> Building sample fixtures and test projects"
	SAMPLE_PIDS=()
	for sample in samples/DnSpy.SampleLibrary/DnSpy.SampleLibrary.csproj samples/DnSpy.SampleConsole/DnSpy.SampleConsole.csproj; do
		dotnet build "$sample" -c "$CONFIGURATION" --no-restore -v:minimal --nologo &
		SAMPLE_PIDS+=("$!")
	done
	for pid in "${SAMPLE_PIDS[@]}"; do
		if ! wait "$pid"; then
			echo "error: sample fixture build failed" >&2
			exit 1
		fi
	done
	TEST_BUILD_PIDS=()
	for project in "${TEST_PROJECTS[@]}"; do
		dotnet build "$project" -c "$CONFIGURATION" --no-restore --no-dependencies -v:minimal --nologo &
		TEST_BUILD_PIDS+=("$!")
	done
	TEST_BUILD_FAILED=0
	for pid in "${TEST_BUILD_PIDS[@]}"; do
		if ! wait "$pid"; then
			TEST_BUILD_FAILED=1
		fi
	done
	if [[ "$TEST_BUILD_FAILED" != "0" ]]; then
		echo "error: test project build failed" >&2
		exit 1
	fi
	echo "==> Running test suites in parallel (core, extensions, headless UI)"
	TEST_LOGS="$(mktemp -d "${TMPDIR:-/tmp}/dnspy-next-test-logs.XXXXXX")"
	run_suite() {
		local name="$1"
		local project="$2"
		if dotnet test "$project" -c "$CONFIGURATION" --no-build -v:minimal --nologo >"$TEST_LOGS/$name.log" 2>&1; then
			echo "0" > "$TEST_LOGS/$name.status"
		else
			echo "$?" > "$TEST_LOGS/$name.status"
		fi
	}
	run_suite core tests/DnSpy.Core.Tests/DnSpy.Core.Tests.csproj &
	run_suite extensions tests/DnSpy.Extensions.Tests/DnSpy.Extensions.Tests.csproj &
	wait
	# Run the CPU-heavy Avalonia headless suite alone so its shards do not contend
	# with Core/Extensions for the available cores (which can trip test timeouts).
	(
		if "$ROOT/scripts/run-app-tests.sh" \
			"$ROOT/tests/DnSpy.App.Tests/bin/$CONFIGURATION/net11.0/DnSpy.App.Tests.dll" \
			>"$TEST_LOGS/app.log" 2>&1; then
			echo "0" > "$TEST_LOGS/app.status"
		else
			echo "$?" > "$TEST_LOGS/app.status"
		fi
	)
	TEST_FAILED=0
	for suite in core extensions app; do
		cat "$TEST_LOGS/$suite.log"
		if [[ "$(cat "$TEST_LOGS/$suite.status")" != "0" ]]; then
			echo "Test suite failed: $suite" >&2
			TEST_FAILED=1
		fi
	done
	rm -rf "$TEST_LOGS"
	if [[ "$TEST_FAILED" != "0" ]]; then
		exit 1
	fi
fi

if [[ "$PUBLISH" == "1" ]]; then
	OUT="$ROOT/artifacts/dnspy"
	BIN="$OUT/bin"
	rm -rf "$OUT"
	mkdir -p "$BIN"
	RUNTIME_LOWER="${RUNTIME,,}"
	if [[ "$RUNTIME_LOWER" == win* ]]; then
		APP_EXE="dnSpy.exe"
		CLI_EXE="dnspy-cli.exe"
	else
		APP_EXE="dnSpy"
		CLI_EXE="dnspy-cli"
	fi

	echo "==> Publishing desktop app and CLI to artifacts/dnspy/bin ($RUNTIME)"
	PUBLISH_ARGS=(-c "$CONFIGURATION" -r "$RUNTIME" -o "$BIN" -v:minimal --nologo -p:IncludeExampleExtensions=false)
	if [[ "$SELF_CONTAINED" == "1" ]]; then
		PUBLISH_ARGS+=(--self-contained true)
	else
		PUBLISH_ARGS+=(--self-contained false)
	fi
	dotnet publish src/DnSpy.App/DnSpy.App.csproj "${PUBLISH_ARGS[@]}"
	dotnet publish src/DnSpy.Cli/DnSpy.Cli.csproj "${PUBLISH_ARGS[@]}"

	# Make sure the platform-matching helper tools and docs land in bin/ even if MSBuild content items change.
	if [[ "$RUNTIME_LOWER" == win* ]]; then
		if [[ -d "$ROOT/tools/netcoredbg-win64" ]]; then
			mkdir -p "$BIN/tools/netcoredbg"
			cp -a "$ROOT/tools/netcoredbg-win64/." "$BIN/tools/netcoredbg/"
		fi
		ILASM_SRC="${NUGET_PACKAGES:-$HOME/.nuget/packages}/runtime.${RUNTIME_LOWER}.microsoft.netcore.ilasm/11.0.1/runtimes/${RUNTIME_LOWER}/native/ilasm.exe"
		if [[ -f "$ILASM_SRC" ]]; then
			cp -f "$ILASM_SRC" "$BIN/ilasm.exe"
		fi
	else
		if [[ -x "$ROOT/tools/netcoredbg/netcoredbg" ]]; then
			mkdir -p "$BIN/tools/netcoredbg"
			cp -a "$ROOT/tools/netcoredbg/." "$BIN/tools/netcoredbg/"
		fi
		ILASM_SRC="${NUGET_PACKAGES:-$HOME/.nuget/packages}/runtime.${RUNTIME_LOWER}.microsoft.netcore.ilasm/11.0.1/runtimes/${RUNTIME_LOWER}/native/ilasm"
		if [[ -f "$ILASM_SRC" ]]; then
			cp -f "$ILASM_SRC" "$BIN/ilasm"
			chmod +x "$BIN/ilasm"
		fi
	fi
	cp README.md LICENSE "$BIN/" 2>/dev/null || true

	# Example extensions are development/test fixtures; never ship them in published artifacts.
	rm -rf "$BIN"/DnSpy.Extension.Examples*
	EXAMPLE_OUTPUT="$(find "$OUT" \( -name 'DnSpy.Extension.Examples*' -o -type d -name 'Examples' \) -print -quit)"
	if [[ -n "$EXAMPLE_OUTPUT" ]]; then
		echo "error: example extension output found in published artifacts: $EXAMPLE_OUTPUT" >&2
		exit 1
	fi

	PATCHER_DLL="$ROOT/Build/AppHostPatcher/bin/$CONFIGURATION/net11.0/AppHostPatcher.dll"
	if [[ ! -f "$PATCHER_DLL" ]]; then
		echo "==> Building AppHostPatcher"
		dotnet build "$ROOT/Build/AppHostPatcher/AppHostPatcher.csproj" -c "$CONFIGURATION" -v:minimal --nologo
	fi
	for exe in "$APP_EXE" "$CLI_EXE"; do
		if [[ ! -f "$BIN/$exe" ]]; then
			echo "error: published apphost not found: $BIN/$exe" >&2
			exit 1
		fi
		mv "$BIN/$exe" "$OUT/$exe"
		dotnet "$PATCHER_DLL" "$OUT/$exe" -d bin
	done
	echo "==> Published: $OUT/$APP_EXE and $OUT/$CLI_EXE (dependencies in bin/)"
fi

echo "==> Done"
