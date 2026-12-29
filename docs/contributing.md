# Contributing

## Repository rules

- Keep `README.md` user-facing (features, screenshots, install/use). Build internals,
  testing recipes, architecture notes and traps live in `docs/`.
- A baseline dnSpyEx build (not included in this repository) is reference material only for parity
  comparisons. Treat it as read-only; point `DNSPY_BASELINE_DIR` in the gitignored `.env` file (copy
  `.env.example`) at its published dnSpy binaries to run the baseline parity tests. Its GPLv3 code and
  assets may be adapted when compatible with this project's GPLv3 license (keep attribution); do not
  copy Windows-only dependencies.
- Update the relevant `docs/*.md` file in the same change as the behaviour it describes. The
  repository must never be in a state where the docs disagree with the build.
- When you learn something the next agent would rediscover the hard way, add a numbered entry to
  `docs/implementation-traps.md` (see the rules at the top of that file). Use the output of
  `date '+%m/%d/%Y %I:%M %p'` for the entry timestamp.
- Run the verification described in [testing.md](testing.md) before claiming completion; Tear
  models and rendered-frame checks are required for the changes listed there.

## Branch workflow

- Do not commit or push directly to `main`. Work on `dev` (create it from `main` if needed) as
  described in [`AGENTS.md#branch-workflow-for-large-changes`](../AGENTS.md#branch-workflow-for-large-changes).
- When releasing a new dnSpy Next update, merge `dev` into `main` and keep `dev`; do not
  delete it after the release.

## Versioning

- The app version lives in `Directory.Build.props`:
  - `<Version>X.Y.Z</Version>` feeds the assembly and file versions (`X.Y.Z.0`).
  - `<InformationalVersion>vX.Y.Z</InformationalVersion>` is the dnSpyEx-style informational
    version. User-facing output strips the leading `v`.
- Release tags and releases follow dnSpyEx's versioning: `vX.Y.Z` for stable releases and
  `vX.Y.Z-rcN` for release candidates.
- Choose the bump based on scope:
  - **Patch** (`X.Y.Z+1`): bug fixes, small internal changes, docs/test-only changes, or
    narrowly scoped behaviour fixes with no new user-facing surface.
  - **Minor** (`X.Y+1.0`): backward-compatible features, new user-facing behaviour, new CLI/MCP
    tools or options, new platform or build support, or medium/large refactors.
  - **Major** (`X+1.0.0`): breaking changes to CLI/MCP/debugger/editing behaviour, assembly
    editing semantics, or compatibility with existing scripts/workflows.
- Do not stack a bump on top of an unreleased bump of the same or smaller scope. Before bumping,
  check `git log origin/main..dev` (and the version against the latest release tag): the current
  version already reflects the highest-scope bump among commits not yet covered by a release. A
  later change of the same or smaller scope adds no bump; a higher-scope change raises it to the
  next tier only:
  - Patch after an unreleased patch bump: no bump.
  - Minor or major after an unreleased patch bump: bump to the next minor or major.
  - Patch or minor after an unreleased minor bump: no bump.
  - Major after an unreleased minor bump: bump to the next major.
  - Any change after an unreleased major bump: no bump until that batch is released.
- Update `Directory.Build.props` for the bump. Release candidates use a `vX.Y.Z-rcN` tag
  against the same base version; they do not change the base version in `Directory.Build.props`.
- When in doubt, prefer the smaller bump that accurately reflects compatibility impact, and
  mention a version bump in the commit summary only when you actually make one.

## Committing

* Commit verified work instead of leaving it in the tree. Stage only the files your change
  touched: `git status` before staging, because other agents leave WIP in this tree.
