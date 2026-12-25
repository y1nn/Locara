# Locara Agent Instructions

## Communication & Style

- Write all agent instructions, subagent briefs, review feedback, and internal coordination in English.
- Communicate directly with the user in clear, simple Arabic. Keep commands, code identifiers, and file paths in their original form.
- The user prefers plain-language explanations and automated verification over manual code-diff review; run builds, tests, and privacy checks automatically and report concrete pass/fail outcomes.

## Git, Branching & Privacy

- Base all development work and worktrees on `dev` (`main` is PR-only via `origin`).
- Never run `git commit`, `git push`, `git tag`, `merge`, or publish releases without explicit user approval.
- Never commit `.local/`, local machine paths, usernames, credentials, private game titles, or unauthorized changes to `packages.lock.json`, `packages.windows-x64.lock.json`, or `global.json`.

## Delegation & Supervision

- Use the native agent/delegation features of the hosting application unless the user explicitly asks otherwise.
- Split parallel edits into isolated `dev`-based Git worktrees with exclusive file ownership; serialize edits if worktree isolation is unavailable. Read-only reviews may run in parallel.
- Inspect every worker's diff and verification evidence before integrating locally, and verify the integrated result in the primary physical checkout (not via a junction path).

## Context & Progressive Disclosure

- **Machine-local paths & state:** Read `.local/TOOLCHAIN.md` and `.local/SESSION_HANDOFF.md` if present (both are gitignored local files).
- **Operational reference:** Read `docs/SESSION_HANDOFF.md` for build/test/packaging commands and release notes; read `ARCHITECTURE.md` only when working across subsystems.
- **Scoped domain rules:** `.agents/rules/*.md` automatically injects binary engine invariants, Arabic pipeline rules, storage/lockfile rules, translation/privacy rules, and release/QA procedures when relevant files or tasks are active.
- **Automated safety gates:** `.agents/hooks.json` enforces pre-tool privacy, lockfile, and Git approval guards.
