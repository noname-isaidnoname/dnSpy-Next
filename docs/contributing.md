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

## Committing

* Commit verified work instead of leaving it in the tree. Stage only the files your change
  touched: `git status` before staging, because other agents leave WIP in this tree.
