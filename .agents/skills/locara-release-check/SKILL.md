---
name: locara-release-check
description: Standard local verification runbook before opening a Locara PR or creating a release tag (privacy guard, locked restore, strict Release build, full xUnit suite, version sync, and Windows x64 package validation).
---

# Locara Release & PR Verification Runbook

Run all commands from the primary physical repository checkout (never through a symlink or junction path). Check `.local/TOOLCHAIN.md` first if present to use the pinned `.NET 10.0.404` `dotnet.exe`.

## 1. Branch, Lockfile & Privacy Preflight

1. Confirm current branch is `dev` (`git branch --show-current`).
2. Confirm no tracked files under `.local/`: `git ls-files -- '.local/*'`.
3. Confirm no unintended lockfile edits: `git diff --name-only HEAD -- '*lock.json'`.
4. Run `git diff --check` to catch whitespace issues.
5. Run the CI privacy leak regex (matching `.github/workflows/ci.yml`) against tracked files and confirm zero matches.

## 2. Locked Restore, Strict Build & Full Tests

```powershell
& $dotnet restore Locara.slnx --locked-mode
& $dotnet build Locara.slnx -c Release --no-restore --no-incremental -p:TreatWarningsAsErrors=true
& $dotnet test Locara.slnx -c Release --no-build
```

Verify `0 Warning(s)`, `0 Error(s)`, and `0` failed tests.

## 3. Version Sync & Windows x64 Package Verification (for Release Candidates)

```powershell
powershell -ExecutionPolicy Bypass -File scripts/Test-ReleaseVersion.ps1 -Tag v<version>
powershell -ExecutionPolicy Bypass -File scripts/Test-WindowsPackage.Tests.ps1
powershell -ExecutionPolicy Bypass -File scripts/Publish-Windows.ps1 -Dotnet $dotnet
```

Confirm both `Locara-windows-x64.zip` and `Locara-windows-x64.zip.sha256` are emitted cleanly and pass `Test-WindowsPackage.ps1`.

## 4. Reporting

Present a concise pass/fail verification table to the user in Arabic before requesting authorization for any `git commit`, `git push`, `gh pr merge`, or version tag.
