# Releases

## Versioning

The app version lives in `Directory.Build.props`:

- `<Version>X.Y.Z</Version>` feeds the assembly and file versions (`X.Y.Z.0`).
- `<InformationalVersion>vX.Y.Z</InformationalVersion>` is the informational version shown by the app,
  CLI and MCP server (the leading `v` is stripped from user-facing output).

Release tags and GitHub releases follow dnSpyEx's versioning: `vX.Y.Z` for stable releases and
`vX.Y.Z-rcN` for release candidates. See
[contributing.md#versioning](contributing.md#versioning) for bump rules.

## Artifacts

Two workflows produce builds:

- `.github/workflows/ci.yml` builds and tests pushes and pull requests, and uploads Debug build
  artifacts named `dnspy-debug-<rid>-<variant>` for `linux-x64` and `win-x64`, each as a
  `self-contained` and a `framework-dependent` build (containing the `artifacts/dnspy`
  apphost-plus-`bin/` layout).
- `.github/workflows/release.yml` builds Release archives for `linux-x64` and `win-x64`, each as
  `self-contained` and `framework-dependent`, generates `SHA256SUMS`, and publishes a GitHub
  release.

Published layouts keep only the apphost launchers at the top level (`dnSpy` and `dnspy-cli` on
Linux, `dnSpy.exe` and `dnspy-cli.exe` on Windows); assemblies, runtime files, tools and docs
are under `bin/`. Self-contained archives bundle the .NET 11 runtime. Framework-dependent
archives are smaller and require .NET 11 to be installed. Published artifacts and release
archives exclude example extension output (`DnSpy.Extension.Examples.*`); example extensions are
development/test fixtures only. `build.sh` prunes and checks the publish directory after
publishing, and `scripts/package-release.sh` fails if example output appears in staging or in any
archive listing.

Release asset names:

- `dnSpy-Next-<version>-linux-x64-self-contained.tar.gz`
- `dnSpy-Next-<version>-linux-x64-framework-dependent.tar.gz`
- `dnSpy-Next-<version>-win-x64-self-contained.zip`
- `dnSpy-Next-<version>-win-x64-framework-dependent.zip`
- `SHA256SUMS`

The local equivalent is `scripts/package-release.sh`:

```bash
./build.sh --configuration Release --no-publish   # build and all test suites
./scripts/smoke.sh                                # end-to-end smoke test (Xvfb UI + CLI)
./scripts/package-release.sh --skip-tests         # build all four archives + SHA256SUMS
./scripts/package-release.sh                      # runs the test gate first, then packages
```

Archives and checksums are written to `artifacts/release/`. `--version X.Y.Z` overrides the
version read from `Directory.Build.props`; `--output <dir>` selects another output directory.

## Publishing a release

The release workflow runs on two triggers:

1. **Manual dispatch (stable release):** choose the workflow ref (normally `main`) and optionally
   pass Markdown release notes. The workflow reads `X.Y.Z` from `Directory.Build.props`,
   refuses an existing `vX.Y.Z` tag or release, builds and tests all variants, creates the
   `vX.Y.Z` tag at the selected commit, and publishes the release as Latest.
2. **Tag push:** pushing an existing `vX.Y.Z` or `vX.Y.Z-rcN` tag publishes that tag. The
   workflow verifies the tag's base version matches `Directory.Build.props`, refuses an existing
   release, marks `-rcN` releases as prereleases, and uses the tag as the release title.

Recommended flow:

1. On `dev`, update the version in `Directory.Build.props` according to
   [contributing.md#versioning](contributing.md#versioning), if this batch warrants a bump.
2. Verify: `./build.sh --configuration Release --no-publish` and `./scripts/smoke.sh`.
   Commit the change on `dev`, push `dev`, and merge `dev` into `main` without deleting
   `dev`. Wait for CI to pass on `main`.
3. Write release notes to a scratch file (for example
   `/tmp/opencode/dnSpy-Next-X.Y.Z-release-notes.md`). Keep the dnSpyEx style: sections such as
   `## New features` and `## Improvements and bug fixes` with short factual bullets. The
   workflow appends `## Downloads` and `Built from commit ...`; leave those out.
4. Dispatch manually, or tag and push:

   ```bash
   gh workflow run release.yml --ref main --field description=@/tmp/opencode/dnSpy-Next-X.Y.Z-release-notes.md
   # or: git tag vX.Y.Z && git push origin vX.Y.Z
   # or: git tag vX.Y.Z-rc1 && git push origin vX.Y.Z-rc1
   ```

5. Watch the workflow with `gh run watch <id> --exit-status --interval 20` (or
   `gh run list --workflow release.yml`). If any job fails, fix the cause and rerun; do not claim
   success early.
6. Verify with `gh release view <tag> --json name,tagName,assets,body,url,isPrerelease`: the
   release must be built from the intended commit, be Latest for a stable release (or a
   prerelease for `-rcN`), and carry the four archives plus `SHA256SUMS`. Check the checksums
   with `cd artifacts/release && sha256sum -c SHA256SUMS` after downloading or rebuilding them.

Notes:

- GitHub's `GITHUB_TOKEN` creates releases as `github-actions[bot]`; the repository must allow
  Actions to create releases. The build job is read-only; only the publish job has
  `contents: write`.
- Existing tags and releases are never overwritten. Manual dispatch refuses an existing tag or
  release; a tag push refuses an existing release.
- `SHA256SUMS` detects corruption, not malicious replacements. Releases are not signed and no
  independent provenance verification is provided.
- Release artifacts are not a substitute for independent security review. Review changes,
  licenses, dependencies and secrets before publishing.
