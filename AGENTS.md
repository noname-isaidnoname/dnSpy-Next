# AGENTS.md — dnSpy Next

Native cross-platform rebuild of dnSpy on .NET 11 and Avalonia 12 for Linux and Windows. This file is the entry point and repository rules for agents. Internal docs live in `docs/`; start at [`docs/README.md`](docs/README.md) and read the relevant sections **before** proceeding with the user's tasks.

Keep `README.md` user-facing (features, screenshots, install/use); put build internals, testing recipes, architecture notes and traps in `docs/`.

# Documentation map

| Document | What it covers |
| --- | --- |
| [`docs/README.md`](docs/README.md) | Documentation index and conventions |
| [`docs/architecture.md`](docs/architecture.md) | Repository layout, workspace/editing flows, DAP debugging, extension discovery, BAML, UI copy/localization |
| [`docs/build-and-install.md`](docs/build-and-install.md) | Build script, solution build rules, test/publish commands, published layout, smoke/screenshot/Tear scripts, automation and CLI paths |
| [`docs/testing.md`](docs/testing.md) | Test suites, Tear model rules and workflow, rendered-frame checks, Xvfb automation checks, round-trip and baseline parity tests |
| [`docs/releases.md`](docs/releases.md) | Release artifacts, CI/release workflows, versioning, publishing and verifying releases |
| [`docs/implementation-traps.md`](docs/implementation-traps.md) | Numbered hard-won traps across Avalonia, dnlib/ILAsm, netcoredbg, editing, viewer, debugger, localization and builds |
| [`docs/contributing.md`](docs/contributing.md) | Repository rules, docs-sync rules, trap-entry rules, versioning, branch workflow, committing |
| [`docs/AUTOMATION.md`](docs/AUTOMATION.md) | Full `--automation` script command reference |

## Repository rules

- A baseline dnSpyEx build (not included in this repository) is reference material only for parity comparisons. Treat it as read-only; point `DNSPY_BASELINE_DIR` in the gitignored `.env` file (copy `.env.example`) at its published dnSpy binaries to run the baseline parity tests. Its GPLv3 code and assets may be adapted when compatible with this project's GPLv3 license (keep attribution); do not copy Windows-only dependencies. See [`docs/testing.md`](docs/testing.md).
- Keep `README.md` user-facing; update the relevant `docs/*.md` file in the same change as the behaviour it describes. See [`docs/contributing.md`](docs/contributing.md).
- When you learn something the next agent would rediscover the hard way, add a numbered entry under [`docs/implementation-traps.md`](docs/implementation-traps.md) using the output of `date '+%m/%d/%Y %I:%M %p'` for its timestamp.
- Run the narrowest relevant test filter while iterating, then all three test suites before claiming completion. UI and stateful core/engine changes need Tear models and rendered-frame checks as described in [`docs/testing.md`](docs/testing.md).
- The app version lives in `Directory.Build.props` (`<Version>X.Y.Z</Version>` and `<InformationalVersion>vX.Y.Z</InformationalVersion>`). Release tags and releases use dnSpyEx-style `vX.Y.Z` / `vX.Y.Z-rcN` names. Follow [`docs/contributing.md#versioning`](docs/contributing.md#versioning) before bumping; release steps and verification live in [`docs/releases.md`](docs/releases.md).
- Commit verified work instead of leaving it in the tree. Stage only the files your change touched: `git status` before staging, because other agents leave WIP in this tree. See [`docs/contributing.md#committing`](docs/contributing.md#committing).

## Branch workflow for large changes

This section applies to agents that add a feature, improve behavior, refactor, rewrite, or otherwise
change the codebase beyond a small fix.

Read and explore first. Reading files, searching, and running builds or tests need no branch. Before
you write or edit any code, create or use the `dev` branch from an up-to-date `main`:

```bash
git switch main
git pull --ff-only
git switch dev 2>/dev/null || git switch -c dev
git merge --ff-only main
```

- Do not commit or push changes directly to `main`. Keep `main` clean so clones never pick up
  accidental work-in-progress commits and nobody has to `git revert` or reset them later.
- Do all work and commits on `dev` (or a short-lived topic branch created from `dev` when a
  change needs isolation).
- Other agents may work on their own branches at the same time. Don't switch to, rebase,
  force-push, reset, or delete a branch you didn't create. Run `git status` before staging and
  commit only your files; leave another agent's uncommitted changes alone. The working tree is
  shared state, including submodules and `.build/`, so stay inside the scope of your change and
  don't revert work you didn't write.
- When the change is complete and verified, commit it on `dev`. When releasing a new dnSpy Next
  update, merge `dev` into `main` (for example
  `git switch main && git merge --no-ff dev && git push origin main`), push `dev` too, and do
  **not** delete `dev` after the release. Resolve conflicts without discarding someone else's
  work.
- If the change is not ready for a release, leave it on `dev`, push `dev`, and report the
  commit/branch; do not merge it into `main`.

## Publishing a release

When there are verified commits on `dev`/newer than the latest release, merge `dev` into
`main` (without deleting `dev`), make sure CI is green on `main`, then follow
[`docs/releases.md`](docs/releases.md#publishing-a-release). Either dispatch
`release.yml` manually with release notes or push a `vX.Y.Z` / `vX.Y.Z-rcN` tag. Never
overwrite an existing tag or release, and verify all four archives plus `SHA256SUMS` after the
workflow completes. Do not invent a release when the version was not bumped or no commits need
publishing.
