#!/usr/bin/env bash
# Builds, tests and publishes dnSpy Next for native Linux.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$ROOT"

CONFIGURATION="Release"
SELF_CONTAINED=0
RUN_TESTS=1
PUBLISH=1
RUNTIME="linux-x64"

usage() {
	cat <<'EOF'
Usage: ./build.sh [options]

Options:
  -c, --configuration <Debug|Release>  Build configuration (default: Release)
      --self-contained                 Publish self-contained binaries for linux-x64
      --no-tests                       Skip the unit/headless UI test suites
      --no-publish                     Build and test, but skip publishing artifacts/dnspy
      --runtime <rid>                  Runtime identifier for self-contained publish (default: linux-x64)
  -h, --help                           Show this help
EOF
}

while [[ $# -gt 0 ]]; do
	case "$1" in
		-c|--configuration) CONFIGURATION="$2"; shift 2 ;;
		--self-contained) SELF_CONTAINED=1; shift ;;
		--no-tests) RUN_TESTS=0; shift ;;
		--no-publish) PUBLISH=0; shift ;;
		--runtime) RUNTIME="$2"; shift 2 ;;
		-h|--help) usage; exit 0 ;;
		*) echo "error: unknown option '$1'" >&2; usage >&2; exit 2 ;;
	esac
done

echo "==> Restoring solution ($CONFIGURATION)"
dotnet restore dnSpy.slnx -v:minimal

echo "==> Building solution"
dotnet build dnSpy.slnx -c "$CONFIGURATION" --no-restore -v:minimal --nologo

if [[ "$RUN_TESTS" == "1" ]]; then
	echo "==> Running core tests"
	dotnet test tests/DnSpy.Core.Tests/DnSpy.Core.Tests.csproj -c "$CONFIGURATION" --no-build -v:minimal --nologo
	echo "==> Running extension tests"
	dotnet test tests/DnSpy.Extensions.Tests/DnSpy.Extensions.Tests.csproj -c "$CONFIGURATION" --no-build -v:minimal --nologo
	echo "==> Running headless UI tests"
	dotnet test tests/DnSpy.App.Tests/DnSpy.App.Tests.csproj -c "$CONFIGURATION" --no-build -v:minimal --nologo
fi

if [[ "$PUBLISH" == "1" ]]; then
	OUT="$ROOT/artifacts/dnspy"
	rm -rf "$OUT"
	mkdir -p "$OUT"
	PUBLISH_ARGS=(-c "$CONFIGURATION" -o "$OUT" -v:minimal --nologo)
	if [[ "$SELF_CONTAINED" == "1" ]]; then
		PUBLISH_ARGS+=(-r "$RUNTIME" --self-contained true)
	fi
	echo "==> Publishing desktop app to artifacts/dnspy"
	dotnet publish src/DnSpy.App/DnSpy.App.csproj "${PUBLISH_ARGS[@]}"
	echo "==> Publishing CLI to artifacts/dnspy"
	dotnet publish src/DnSpy.Cli/DnSpy.Cli.csproj "${PUBLISH_ARGS[@]}"
	# Make sure native helper tools are next to the published binaries even if MSBuild content items change.
	if [[ -x "$ROOT/tools/netcoredbg/netcoredbg" ]]; then
		mkdir -p "$OUT/tools/netcoredbg"
		cp -a "$ROOT/tools/netcoredbg/." "$OUT/tools/netcoredbg/"
	fi
	ILASM_SRC="${NUGET_PACKAGES:-$HOME/.nuget/packages}/runtime.linux-x64.microsoft.netcore.ilasm/11.0.1/runtimes/linux-x64/native/ilasm"
	if [[ -f "$ILASM_SRC" ]]; then
		cp -f "$ILASM_SRC" "$OUT/ilasm"
		chmod +x "$OUT/ilasm"
	fi
	cp README.md LICENSE "$OUT/" 2>/dev/null || true
	echo "==> Published: $OUT/dnSpy and $OUT/dnspy-cli"
fi

echo "==> Done"
