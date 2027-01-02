#!/usr/bin/env bash
# Headless end-to-end smoke test: CLI commands, exported project build, and the real
# desktop UI driven by automation under Xvfb. Run from anywhere.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

echo "==> Building samples, app and CLI (Debug)"
BUILD_PIDS=()
for project in \
	samples/DnSpy.SampleLibrary/DnSpy.SampleLibrary.csproj \
	samples/DnSpy.SampleConsole/DnSpy.SampleConsole.csproj \
	src/DnSpy.App/DnSpy.App.csproj; do
	dotnet build "$project" -v:q --nologo &
	BUILD_PIDS+=("$!")
done
for pid in "${BUILD_PIDS[@]}"; do
	if ! wait "$pid"; then
		echo "error: Debug build failed" >&2
		exit 1
	fi
done
# App already built the shared Core/Extensions dependency graph, so CLI only needs its own project.
dotnet build src/DnSpy.Cli/DnSpy.Cli.csproj --no-dependencies -v:q --nologo

SAMPLE="samples/DnSpy.SampleLibrary/bin/Debug/net11.0/DnSpy.SampleLibrary.dll"
CLI=(dotnet "src/DnSpy.Cli/bin/Debug/net11.0/dnspy-cli.dll")
TMP="$(mktemp -d "${TMPDIR:-/tmp}/dnspy-next-smoke.XXXXXX")"
trap 'rm -rf "$TMP"; rm -rf /tmp/dnspy-next-smoke /tmp/dnspy-next-smoke-export' EXIT

echo "==> CLI: version, info, decompile, IL, search, analyze"
VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props | head -1)"
"${CLI[@]}" --version | tee "$TMP/version.txt"
grep -q "dnspy-cli ${VERSION}" "$TMP/version.txt"

"${CLI[@]}" info "$SAMPLE" > "$TMP/info.txt"
grep -q "Name:.*DnSpy.SampleLibrary" "$TMP/info.txt"
grep -q "Target framework:.*.NETCoreApp,Version=v11.0" "$TMP/info.txt"
grep -q "MVID:.*[0-9a-f]\{8\}-" "$TMP/info.txt"

"${CLI[@]}" decompile "$SAMPLE" --type DnSpy.SampleLibrary.TaskBoard > "$TMP/TaskBoard.cs"
grep -q "public sealed class TaskBoard" "$TMP/TaskBoard.cs"
grep -q "BuildReportAsync" "$TMP/TaskBoard.cs"

"${CLI[@]}" il "$SAMPLE" --method DnSpy.SampleLibrary.TaskBoard::Classify > "$TMP/Classify.il"
grep -q "\.method" "$TMP/Classify.il"
grep -q "ldstr" "$TMP/Classify.il"
"${CLI[@]}" il "$SAMPLE" --whole > "$TMP/whole.il"
grep -q "\.assembly extern System.Runtime" "$TMP/whole.il"

"${CLI[@]}" search "$SAMPLE" StreamAsync > "$TMP/search.txt"
grep -q "TaskBoard.StreamAsync" "$TMP/search.txt"
"${CLI[@]}" search "$SAMPLE" "critical:" --kind strings > "$TMP/strings.txt"
grep -q "string in DnSpy.SampleLibrary.TaskBoard.Classify" "$TMP/strings.txt"

"${CLI[@]}" analyze "$SAMPLE" DnSpy.SampleLibrary.TaskBoard::BuildReportAsync > "$TMP/analyze.txt"
grep -q "Callees (4)" "$TMP/analyze.txt"
grep -q "Fields Accessed (5)" "$TMP/analyze.txt"

echo "==> CLI: export + dotnet build of the exported project"
"${CLI[@]}" export "$SAMPLE" -o "$TMP/exported" | tee "$TMP/export.txt"
grep -q "Exported DnSpy.SampleLibrary" "$TMP/export.txt"
dotnet build "$TMP/exported/DnSpy.SampleLibrary/DnSpy.SampleLibrary.csproj" -v:q --nologo | tail -3

echo "==> UI: launching real app + Roslyn C# editing/IL/dialog automation under Xvfb"
rm -rf /tmp/dnspy-next-smoke
mkdir -p /tmp/dnspy-next-smoke/app
cp "$SAMPLE" /tmp/dnspy-next-smoke/app/
cp "${SAMPLE%.dll}.pdb" /tmp/dnspy-next-smoke/app/ 2>/dev/null || true
xvfb-run -a -s "-screen 0 1600x1000x24" \
	dotnet src/DnSpy.App/bin/Debug/net11.0/dnSpy.dll --automation automation/smoke.txt | tee "$TMP/ui.txt"
grep -q "RESULT: OK" "$TMP/ui.txt"
test -f automation/smoke.log
tail -1 automation/smoke.log | grep -q "RESULT: OK"
test -s /tmp/dnspy-next-smoke/app/saved.dll
"${CLI[@]}" decompile /tmp/dnspy-next-smoke/app/saved.dll --type DnSpy.SampleLibrary.TaskBoard > "$TMP/edited.cs"
grep -q "smoke-edited" "$TMP/edited.cs"
grep -q "smoke-imported" "$TMP/edited.cs"
grep -q "ListenerCount" "$TMP/edited.cs"

echo "==> Smoke test passed"
