---
trigger: model_decision
description: "Locara build, test, worktree verification (Identity.RequireNoLinks), Release version validation, Windows x64 packaging, and PR/Release checklists."
---

# Locara Build, QA & Release Procedures

1. **Worktree test pitfall:** Build inside worker worktrees with `dotnet build Locara.slnx -c Release --no-restore -p:TreatWarningsAsErrors=true`, but run the full `dotnet test Locara.slnx -c Release --no-build` suite from the primary physical checkout (not a junction/symlink path, as `Identity.RequireNoLinks` rejects reparse points).
2. **Strict Release gate:**
   - Check `.local/TOOLCHAIN.md` (if present) for the pinned `dotnet.exe` matching `global.json`.
   - Run `dotnet restore Locara.slnx --locked-mode`.
   - Run `dotnet build Locara.slnx -c Release --no-restore -p:TreatWarningsAsErrors=true` (must be `0` warnings, `0` errors).
   - Run full `dotnet test Locara.slnx -c Release --no-build`.
3. **Windows packaging & release version checks:**
   - Run `scripts/Test-ReleaseVersion.ps1 -Tag v<version>` before tagging.
   - Run `scripts/Test-WindowsPackage.Tests.ps1` and `scripts/Publish-Windows.ps1` (with `-Dotnet` when using a side-by-side SDK) to verify `Locara-windows-x64.zip` and `.sha256`.
4. **Pre-commit privacy gate:** Confirm `git ls-files -- '.local/*'` is empty, `git diff --check` passes, lockfiles are untouched, and no local paths, usernames, or API keys exist in tracked files.
5. **No unapproved Git mutations:** Wait for explicit user approval before committing, pushing, merging PRs, or creating version tags.
