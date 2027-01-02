#!/usr/bin/env bash
# Builds Release archives for Linux and Windows x64 in self-contained and framework-dependent variants,
# then writes SHA256SUMS. Archives go to artifacts/release/ by default.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

VERSION=""
OUT="$ROOT/artifacts/release"
SKIP_TESTS=0
CONFIGURATION="Release"

usage() {
	cat <<'EOF'
Usage: ./scripts/package-release.sh [options]

Options:
      --version <X.Y.Z>      Release version (default: <Version> from Directory.Build.props)
      --output <dir>         Output directory (default: artifacts/release)
      --skip-tests           Skip the Release build + all test suites gate
  -c, --configuration <cfg>  Build configuration (default: Release)
  -h, --help                 Show this help

Builds Linux and Windows x64 archives in both framework-dependent and self-contained variants.
EOF
}

while [[ $# -gt 0 ]]; do
	case "$1" in
		--version) VERSION="$2"; shift 2 ;;
		--output) OUT="$2"; shift 2 ;;
		--skip-tests) SKIP_TESTS=1; shift ;;
		-c|--configuration) CONFIGURATION="$2"; shift 2 ;;
		-h|--help) usage; exit 0 ;;
		*) echo "error: unknown option '$1'" >&2; usage >&2; exit 2 ;;
	esac
done

if [[ -z "$VERSION" ]]; then
	VERSION="$(sed -n 's:.*<Version>\([^<]*\)</Version>.*:\1:p' Directory.Build.props | head -n1)"
fi
if [[ ! "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-rc[0-9]+)?$ ]]; then
	echo "error: invalid version '$VERSION' (expected X.Y.Z or X.Y.Z-rcN)" >&2
	exit 2
fi

if [[ "$SKIP_TESTS" == "0" ]]; then
	echo "==> Running test gate ($CONFIGURATION build, all test suites)"
	./build.sh --configuration "$CONFIGURATION" --no-publish
fi

rm -rf "$OUT"
mkdir -p "$OUT"
WORK="$(mktemp -d "${TMPDIR:-/tmp}/dnspy-next-release.XXXXXX")"
trap 'rm -rf "$WORK"' EXIT

check_no_example_extensions() {
	local target="$1"
	local found
	found="$(find "$target" \( -name 'DnSpy.Extension.Examples*' -o -type d -name 'Examples' \) -print -quit)"
	if [[ -n "$found" ]]; then
		echo "error: example extension output found in release staging: $found" >&2
		exit 1
	fi
}

check_archive_no_example_extensions() {
	local archive="$1"
	local listing
	if [[ "$archive" == *.zip ]]; then
		listing="$(unzip -Z1 "$archive")"
	else
		listing="$(tar -tzf "$archive")"
	fi
	if grep -qE '(^|/)(DnSpy\.Extension\.Examples[^/]*|Examples)(/|$)' <<<"$listing"; then
		echo "error: example extension output found in release archive: $archive" >&2
		exit 1
	fi
}

for rid in linux-x64 win-x64; do
	for variant in framework-dependent self-contained; do
		build_args=(--configuration "$CONFIGURATION" --runtime "$rid" --no-tests)
		if [[ "$variant" == "self-contained" ]]; then
			build_args+=(--self-contained)
		else
			build_args+=(--no-self-contained)
		fi
		echo "==> Building dnSpy Next $VERSION for $rid ($variant)"
		./build.sh "${build_args[@]}"

		PUBLISHED="$ROOT/artifacts/dnspy"
		check_no_example_extensions "$PUBLISHED"
		BASE="dnSpy-Next-${VERSION}-${rid}-${variant}"
		if [[ "$rid" == linux* ]]; then
			[[ -x "$PUBLISHED/dnSpy" && -x "$PUBLISHED/dnspy-cli" ]] || {
				echo "error: missing Linux apphosts in $PUBLISHED" >&2; exit 1;
			}
			[[ -f "$PUBLISHED/bin/dnSpy.dll" && -f "$PUBLISHED/bin/dnspy-cli.dll" ]] || {
				echo "error: dependencies are not under $PUBLISHED/bin" >&2; exit 1;
			}
			"$PUBLISHED/dnSpy" --version >/dev/null
			"$PUBLISHED/dnspy-cli" --version >/dev/null
		else
			[[ -f "$PUBLISHED/dnSpy.exe" && -f "$PUBLISHED/dnspy-cli.exe" ]] || {
				echo "error: missing Windows apphosts in $PUBLISHED" >&2; exit 1;
			}
			[[ -f "$PUBLISHED/bin/dnSpy.dll" && -f "$PUBLISHED/bin/dnspy-cli.dll" ]] || {
				echo "error: dependencies are not under $PUBLISHED/bin" >&2; exit 1;
			}
			grep -aq 'bin\\dnSpy.dll' "$PUBLISHED/dnSpy.exe" || {
				echo "error: dnSpy.exe apphost was not patched to bin\\dnSpy.dll" >&2; exit 1;
			}
			grep -aq 'bin\\dnspy-cli.dll' "$PUBLISHED/dnspy-cli.exe" || {
				echo "error: dnspy-cli.exe apphost was not patched to bin\\dnspy-cli.dll" >&2; exit 1;
			}
		fi

		cp -a "$PUBLISHED" "$WORK/$BASE"
		if [[ "$rid" == win* ]]; then
			(cd "$WORK" && zip -qr "$OUT/$BASE.zip" "$BASE")
			check_archive_no_example_extensions "$OUT/$BASE.zip"
		else
			tar -C "$WORK" -czf "$OUT/$BASE.tar.gz" "$BASE"
			check_archive_no_example_extensions "$OUT/$BASE.tar.gz"
		fi
		rm -rf "$WORK/$BASE"
	done
done

(cd "$OUT" && sha256sum -- dnSpy-Next-* > SHA256SUMS && sha256sum -c SHA256SUMS)
echo "==> Release archives written to $OUT"
ls -lh "$OUT"
