---
name: locara-session
description: Start/resume a Locara work session safely (read-only state verification without unnecessary builds) or wrap up a session by updating `.local/SESSION_HANDOFF.md` cleanly. Trigger when the user asks to check/resume project status, start a session, or prepare a session handoff.
---

# Locara Session Start & Handoff

## Mode A: Start / Resume Session (Read-Only First)

1. **Read baseline context:** Read `AGENTS.md`, `.local/TOOLCHAIN.md` (if present), and `.local/SESSION_HANDOFF.md` (if present). Read `docs/SESSION_HANDOFF.md` or `ARCHITECTURE.md` only as needed for the active task.
2. **Verify live repository state (read-only — never modify files during initial check):**
   - Check `git branch --show-current`, `git status -s`, `git worktree list`, `git log -n 5 --oneline`, and ahead/behind against `origin`.
   - When accessible, check open PRs, latest CI status, and latest release/tag via the configured `gh` CLI (see `.local/TOOLCHAIN.md`).
   - Compare live state against `.local/SESSION_HANDOFF.md` and highlight any discrepancy, stale worktree, or lockfile/privacy risk.
3. **Avoid unnecessary builds/tests:** Do **not** run `dotnet build` or `dotnet test` on startup unless:
   - the workspace has uncommitted changes,
   - `HEAD` moved since the last verified handoff baseline,
   - a dependency/toolchain change needs verification, or
   - the user asks for verification or implementation.
   Otherwise, report the last verified baseline and note clearly that it was not re-run.
4. **Respond concisely in Arabic:** Summarize current verified state, open PR/CI status, any risks or discrepancies, and the top recommended next step. If no task was given, stop after the summary.

## Mode B: Session Handoff (Wrap-Up Only)

1. **Handoff safety:** Never modify application code, delete files/branches/worktrees, or run Git write commands (`commit`, `push`, `merge`, `tag`) during handoff.
2. **Verify actual final state:** Recheck `git branch --show-current`, `git rev-parse --short HEAD`, `git status -s`, `git worktree list`, open PRs, CI status, and latest tag/release.
3. **Verify `.local/` ignore safety:** Confirm `git check-ignore .local/SESSION_HANDOFF.md` succeeds and `git ls-files -- '.local/*'` is empty before writing.
4. **Update `.local/SESSION_HANDOFF.md` (in English, concise, <80 lines):**
   - Current date, branch, exact `HEAD`, `origin` sync, active worktrees, latest PR/CI, and latest published release.
   - Completed work vs pending/uncommitted work (clearly separated).
   - Last verified restore, Release build, xUnit counts, Windows packaging, and CI run status (clearly separating verified vs unverified checks).
   - Prioritized next steps (linking to `ARCHITECTURE.md`, `docs/SESSION_HANDOFF.md`, and `.agents/rules/` instead of duplicating them; zero credentials or raw secrets).
5. **Confirm & report in Arabic:** Recheck `git status -s` (confirming `.local/` does not appear) and reply briefly in Arabic with the verified state and recommended next starting point.
