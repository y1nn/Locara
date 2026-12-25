---
trigger: glob
globs: "src/Locara.Core/Storage/**, **/packages*.lock.json, global.json, Directory.Build.props"
---

# Locara Storage Schema & Dependency Lockfile Invariants

1. **SQLite WAL `Schema v6`:** Preserve `user_version = 6`, SQLite WAL mode, existing tables, recovery journals, and backward compatibility with existing `.locara` project databases. Do not introduce breaking schema migrations without explicit architectural approval.
2. **Pinned .NET SDK (`global.json`):** Keep exact SDK pinning (`rollForward: disable`). When changing SDK versions or packages, review both `packages.lock.json` and `packages.windows-x64.lock.json` (used for single-file Windows publishing).
3. **Lockfile integrity:** Never modify `packages.lock.json` or `packages.windows-x64.lock.json` casually; restore with `--locked-mode` and verify `git diff --name-only HEAD -- '*lock.json'` stays empty for normal code changes.
4. **Version sync:** Whenever updating `<Version>` in `Directory.Build.props`, keep `PluginVersion` in `src/Locara.UnityRtlFix/UnityRtlFixPlugin.cs` synchronized and validate with `scripts/Test-ReleaseVersion.ps1 -Tag v<version>`.
