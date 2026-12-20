#!/usr/bin/env bash
# Renders the README screenshots from the real desktop UI under Xvfb.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

dotnet build samples/DnSpy.SampleLibrary/DnSpy.SampleLibrary.csproj -v:q --nologo
dotnet build samples/DnSpy.SampleConsole/DnSpy.SampleConsole.csproj -v:q --nologo
dotnet build src/DnSpy.App/DnSpy.App.csproj -v:q --nologo
mkdir -p docs/screenshots

DEMO=/tmp/dnspy-next-showcase
rm -rf "$DEMO"
mkdir -p "$DEMO"
cp samples/DnSpy.SampleLibrary/bin/Debug/net11.0/DnSpy.SampleLibrary.dll "$DEMO/"
cp samples/DnSpy.SampleLibrary/bin/Debug/net11.0/DnSpy.SampleLibrary.pdb "$DEMO/" 2>/dev/null || true

xvfb-run -a -s "-screen 0 1600x1000x24" \
	dotnet src/DnSpy.App/bin/Debug/net11.0/dnSpy.dll --automation automation/showcase.txt

echo "Screenshots written to docs/screenshots/"
ls -lh docs/screenshots/*.png
