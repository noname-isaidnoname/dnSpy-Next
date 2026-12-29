# AGENTS.md — dnSpy Next

Native cross-platform rebuild of dnSpy on .NET 11 and Avalonia 12 for Linux and Windows. This file is the entry point and repository rules for agents. Internal docs live in `docs/`; start at [`docs/README.md`](docs/README.md) and read the relevant sections **before** proceeding with the user's tasks.

Keep `README.md` user-facing (features, screenshots, install/use); put build internals, testing recipes, architecture notes and traps in `docs/`.

# Documentation map

| Document | What it covers |
| --- | --- |
| [`docs/README.md`](docs/README.md) | Documentation index and conventions |
| [`docs/architecture.md`](docs/architecture.md) | Repository layout, workspace/editing flows, DAP debugging, extension discovery, BAML, UI copy/localization |
| [`docs/build-and-install.md`](docs/build-and-install.md) | Build script, solution build rules, test/publish commands, smoke/screenshot/Tear scripts, automation and CLI paths |
| [`docs/testing.md`](docs/testing.md) | Test suites, Tear model rules and workflow, rendered-frame checks, Xvfb automation checks, round-trip and baseline parity tests |
| [`docs/implementation-traps.md`](docs/implementation-traps.md) | Numbered hard-won traps across Avalonia, dnlib/ILAsm, netcoredbg, editing, viewer, debugger, localization and builds |
| [`docs/contributing.md`](docs/contributing.md) | Repository rules, docs-sync rules, trap-entry rules, committing |
| [`docs/AUTOMATION.md`](docs/AUTOMATION.md) | Full `--automation` script command reference |

## Repository rules

- A baseline dnSpyEx build (not included in this repository) is reference material only for parity comparisons. Treat it as read-only; point `DNSPY_BASELINE_DIR` in the gitignored `.env` file (copy `.env.example`) at its published dnSpy binaries to run the baseline parity tests. Its GPLv3 code and assets may be adapted when compatible with this project's GPLv3 license (keep attribution); do not copy Windows-only dependencies. See [`docs/testing.md`](docs/testing.md).
- Keep `README.md` user-facing; update the relevant `docs/*.md` file in the same change as the behaviour it describes. See [`docs/contributing.md`](docs/contributing.md).
- When you learn something the next agent would rediscover the hard way, add a numbered entry under [`docs/implementation-traps.md`](docs/implementation-traps.md) using the output of `date '+%m/%d/%Y %I:%M %p'` for its timestamp.
- Run the narrowest relevant test filter while iterating, then all three test suites before claiming completion. UI and stateful core/engine changes need Tear models and rendered-frame checks as described in [`docs/testing.md`](docs/testing.md).
- Commit verified work instead of leaving it in the tree. Stage only the files your change touched: `git status` before staging, because other agents leave WIP in this tree. See [`docs/contributing.md#committing`](docs/contributing.md#committing).
