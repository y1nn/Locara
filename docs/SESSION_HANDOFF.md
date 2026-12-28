# Locara — Maintainer & Developer Reference

Concise engineering reference for maintaining and extending **Locara** (`v2.1.0`, December 2026).

### Studio 2.1.0

- **Reliability, guidance & UI discoverability (Wave 1):** Bilingual engine capability summaries, Source/Creation `DeploymentAdvisor` steps, safe `PlayerPackage` format whitelist, direct Studio links for Role Models / World Memory / Project Guide / Evidence Report, locked `UnityRtlFixPlugin` Harmony patching, `ProjectStore.OpenReadOnly` + SQLite `busy_timeout`, and version-sync guards in `Test-ReleaseVersion.ps1` and `Test-WindowsPackage.ps1`.
- **CLI parity & testable UI logic (Wave 2):** Extracted `CliParser.cs` with `coverage`, `qa-gate`, `verify`, `evidence`, `team`, `--strict` exit code `3`, and `build` updating `LastOutput`; extracted pure-C# `ThemePalette.cs` and `StudioViewFormatting.cs` linked into `Locara.Checks`; fixed empty-state text refresh on `ToggleLanguage`; added `CliCommandTests.cs` and `DesktopLogicTests.cs`.
- **Core architecture consolidation (Wave 3):** Unified `UnityFsFormat`, `UnityFsBundle`, `UnityFsStream`, `Lz4Block`, and `UnityCrc32` into `Engines/Unity/UnityFsCodec.cs` (preserving the strict `128 KiB` interior LZ4 block invariant and unbounded streaming header reads), separated `UnitySerializedFile.cs` and `UnityTmpArabicPatcher.cs`, extracted `IAiProviderAdapter` wire adapters into `Translation/AiProviderAdapters.cs` for all five providers, synced `ARCHITECTURE.md` to 100% of `src/Locara.Core/**/*.cs`, and added `Wave3RefactorTests.cs`.

### Studio 2.0.0

- **Project guide (`MainWindow.Guided.cs` / `ProjectGuide.cs`):** Nine-step guided workflow (`Scan`, `Scope`, `Models`, `Translate`, `Review`, `Preview`, `Build`, `Verify`, `Recovery`) with async non-blocking SQLite and verification reads off the WPF dispatcher, linked cancellation on close/project switch, `ProjectService.HasCurrentFinalOutput` freshness check (requiring a current, non-stale, read-back-verified final package without duplicating `VerifyOutput`), and unified `DeliveryGuide.NeedsRecovery` precedence for `ModifiedExternally`, `RecoveryRequired`, and `DifferentDestination` without automatic restore or overwriting external edits. `SpeedMode` (`Fast`, `Balanced`, `Professional`) exposes visible tradeoffs while preserving saved user choices and `Simple`/`Advanced` controls.
- **Role-based routing (`TranslationTeam.*`):** Optional `UiModel`, `DialogueModel`, and `RecoveryModel` alongside `SupervisorModel` and `ReviewerModel`. Consented 503 failover resolves the effective specialist model (`TranslationModelForRow`) before cooldown comparison, emits `AgentActivity` and sanitized `team-live.log` entries, isolates shared failed routes via run-scoped `failedRoutes` tracking without aborting distinct healthy lanes or causing duplicate sends, masks `fastMode` when `ReviewDrafts` is active, and preflights `PreviewSampleAsync` against both `MaxRequests` and the lower-bound character budget across known groups before the first send while preserving `WorldMemory` consent rechecks and `SmartReview` caps.
- **Arabic inspection & repair history (`ArabicInspection*`):** Paginated 60-row inspector with `Logical` and `PreShaped` previews (keeping directional marks out of `RawEngineOutput` and saved targets), font glyph coverage notes, explicit single-draft spacing/question-mark proposals (never auto-approved), and up to 64 measurement/fingerprint undo records validated against project, scan, source, status, revision, and target.
- **Engine expansion (`SourceKeyValuesFormat`, `CreationStringTableFormat`, `OutputVerification.Checks.cs`):** Loose Source KeyValues 1 (`resource/*_<locale>.txt` with `gameinfo.txt`, BOM/lexical preservation, Valve tokens) and strict UTF-8 Creation string tables (`.strings`, `.dlstrings`, `.ilstrings` with `.esm/.esp/.esl` stem, padding and shared-record preservation), using saved scan format for ambiguous paths during output verification.
- **Evidence report & v2 build snapshot (`ProjectEvidence`, `OutputVerification`):** Read-only evidence capture with `CanObserve` permitting clearly user-attributed manual appearance observations when automated ID mapping is `Review` or `Untested` on a valid, current, read-back-verified manifest while keeping failed/stale/tampered outputs blocked, and non-overwriting UTF-8 export (`ProjectEvidence.WriteReportFile` with `FileMode.CreateNew`). `OutputEvidence` v2 adds a deterministic SHA-256 `Settings` digest covering language slot, Gettext PO target, GameMaker shaping, Unity RTL plugin, display font ID, Unity/Unreal display options, scoped overrides, and canonically sorted `DisplayGroups.Digest` while preserving v1 legacy manifest compatibility.

### Studio 1.10.0

Open **Quality tools** in the status bar. **Scan coverage** can inspect a different package without selecting it for translation. Quick inventory reads saved decisions. Deep inspection reads supported content again. A new or changed key needs a new scan to establish selection. Report limits, inaccessible content and unknown totals are explicit.

**Dialogue review** lists structural problems and advisory signals. Review the source and proposed draft before selecting a spacing repair. Rejecting a proposal affects the current review only. Undo is available in that dialog while revisions match. Review meaning manually. Automated approval skips flagged lines.

In **World and character memory**, add a cue and reference, then save the list. Sharing is optional. Use a scene-specific cue for prior events to avoid revealing information early. Matching notes can reach all configured team or sample routes. Revoking permission affects subsequent requests. Previously sent requests cannot be recalled.

**Local benchmark** uses a selected OpenAI-compatible loopback model, synthetic text, up to 25 calls including warm-up and the configured limits. For a full comparison allow four workers and an eight-line batch. The suggestion never changes settings. A local proxy may relay requests externally. Samples measure request handling, not semantic quality.

Use **Verify output** on a new build folder. Legacy outputs lack the comparison record. The tool reads files and available receipts. Unsupported, routed or transformed formats may need manual review. Read-back alone cannot establish installation, rollback, restored files or runtime appearance.

### Studio 1.9.1

Check the saved session counts in Setup or Progress before starting a new session. Resume keeps the original membership and batch boundaries. It can use the current worker count and speed. A new session replaces the previous resume point while preserving saved targets. Use **Retry missing lines** for eligible terminal failures. Check provider usage before acknowledging an interrupted request. **Preview saved drafts** runs separately and can include eligible drafts elsewhere in the project. Preview validation checks output files and does not establish in-game rendering. See [state and invalidation](../ARCHITECTURE.md#state-and-invalidation) for checkpoint and count semantics.

### Studio 1.9.0

See [the changelog](../CHANGELOG.md) for user-facing changes. Use the complete Release TRX for test counts. Run the release version gate against the intended tag and verify the checksum and packaged notices. Preserve explicit transfer permission, recovery journals, schema v6 and approval gates.

Unreal display options apply at build time. Logical mode is the default. Scope group overrides and experimental detection to the scanned source and package. Manual overrides precede automatic shaping. Keep detection off by default and restrict automatic processing to subtitles mode. A project with native Arabic support should require no extra display settings. Verify display fingerprints, stale reviews and installation receipts when changing this pipeline.

### Player sharing in 1.9.0

New player recovery data uses the dedicated LocaraPlayer directory. Older receipts remain discoverable for the same destination. A player-only directory and UI fonts must never shadow the existing Locara2 workspace. Preserve the current profile when both have workspace data. Use a disposable user profile for standalone UI tests.

Run `scripts/Publish-Windows.ps1` to build both application entry points. The Windows release embeds the offline player executable. A normal developer build has no bundled installer. Keep the four-file outer ZIP and validate both nested and outer debug metadata. Test an extracted player package against a disposable matching copy, restore, compare SHA-256, then try changed originals and damaged payloads. Validate import defaults separately using two projects.

### Changes in v1.8.2

- Keep the original project folder until all pending installations have been restored. Opening a project inspects its journal. An unreadable or ambiguous record blocks installation and receipt cleanup. The CLI command `restore <project> <receipt> [--destination <copy>]` checks the source identity and copy destination. Legacy copy receipts require the original package manifests and explicit destination. Project names alone cannot prove unique legacy ownership.
- Desktop defaults to a masked, session-only Unreal key for new sources. The CLI option `scan --aes-key` applies only to that scan. The separate `aes-key` command persists a key for the current source, and `--clear` removes it. Arguments can appear in shell history. Existing saved keys remain readable. Default backups omit saved keys and retain project text and paths.
- A new scan invalidates old bridge previews. Retry missing, stale or invalid rows after refresh. Import limits are 64 MiB and 500,000 data rows for review CSV, 128 MiB for an Agent Pack manifest, 500 entries per batch, 16 MiB per reply and 256 MiB for all replies.
- The GameMaker shaping option participates in preview freshness. QA counts approvals within the chosen categories. Synthetic tests cover mixed Unreal packages, interrupted deployment, scan isolation, bridge progress, cost planning, backup privacy and updater acknowledgement. Field checks remain for live Steam, Unity plugin lifecycle, the live GitHub update flow and nonstandard archives.

---

## 1. Build, Test, CI & Publish Commands

- **SDK:** [global.json](../global.json) requires exactly `.NET 10.0.404` with roll-forward disabled. CI checks `dotnet --version` before restore. When upgrading the SDK, review both the solution and Windows publish locks. A patch change can alter the `Microsoft.NET.ILLink.Tasks` version required for single-file publishing.
- **Build & Test:**
  ```powershell
  dotnet restore Locara.slnx --locked-mode
  dotnet build Locara.slnx -c Release --no-restore -p:TreatWarningsAsErrors=true
  dotnet test Locara.slnx -c Release --no-build
  # Fast local iteration (excludes tests marked Slow)
  dotnet test Locara.slnx -c Release --no-build --filter "Category!=Slow"
  ```
- **Continuous Integration:** [CI](../.github/workflows/ci.yml) runs the privacy guard, locked NuGet restore, Release build, xUnit suite and Windows packaging checks. Pull requests run the fast suite. Main pushes and manual runs exercise full packaging without uploading or publishing. Only version tag pushes upload the current package pair and start the release job.
- **Windows x64 Release Package (`Locara-windows-x64.zip` + `.sha256`):**
  ```powershell
  powershell -ExecutionPolicy Bypass -File scripts/Test-WindowsPackage.Tests.ps1
  powershell -ExecutionPolicy Bypass -File scripts/Publish-Windows.ps1
  ```
  *(Pass `-Dotnet 'path\to\dotnet.exe'` if using a side-by-side .NET 10 SDK installation.)*
  The packaging script verifies the four entries against their source files and runs the privacy and checksum checks before moving the pair into its release directory. To recheck a downloaded ZIP, place the matching `.sha256` file beside it and run `./scripts/Test-WindowsPackage.ps1 -ArchivePath ./Locara-windows-x64.zip`. Pattern checks cannot rule out every private value. A matching checksum confirms integrity against that checksum file and does not authenticate its publisher.
  The verifier scans decompressed ZIP members for local paths, account names and credential patterns, including UTF-16LE text. It inspects supported .NET single-file bundles, embedded PE and Portable PDB resources, and the standalone player embedded in Studio. When changing dependencies, review new CodeView path digests and native runtime source paths before allowing them in the executable.

- **Isolated Windows update check.** Use trusted binaries only. After the Release build, supply an older standalone executable, the candidate ZIP with its matching checksum, and the pinned SDK executable.
  ```powershell
  ./scripts/Test-WindowsUpdate.ps1 -PreviousExecutable $previousExe -Package $candidateZip -Dotnet $dotnetExe
  ```
  The check uses the current updater with local release responses and a disposable installation. It exercises startup acknowledgement, automatic rollback and recovery with a locked executable. It runs real desktop processes on a private Windows desktop. It does not exercise the live GitHub transport or the update button.

---

## 2. Architecture & Domain Invariants

- **Full module & subsystem map:** See [ARCHITECTURE.md](../ARCHITECTURE.md) (single source of truth for `src/Locara.Core/`, `src/Locara.Desktop/`, `src/Locara.Cli/`, `src/Locara.UnityRtlFix/`, and `project.db` Schema v6).
- **Scoped engineering rules (auto-loaded in Antigravity):**
  - Binary engine invariants (Unity `128 KiB` LZ4 & TMP `'kern'`, UE5 IoStore & `.uasset+.uexp` `SerialSize`, Godot `PCK v3`, GameMaker `128`-byte `STRG`, Source KV1, Creation UTF-8): [.agents/rules/binary-engines.md](../.agents/rules/binary-engines.md)
  - Arabic display & inspection invariants (`<nobr>` wrapping, no LRM marks in `RawEngineOutput`, explicit repair drafts, canonical `DisplayGroups.Digest`): [.agents/rules/arabic-pipeline.md](../.agents/rules/arabic-pipeline.md)
  - SQLite WAL `Schema v6` & dependency lockfile invariants: [.agents/rules/storage-and-locking.md](../.agents/rules/storage-and-locking.md)
  - Translation privacy, role failover & `OutputEvidence` v2 guardrails: [.agents/rules/translation-and-privacy.md](../.agents/rules/translation-and-privacy.md)
  - Build, worktree QA (`Identity.RequireNoLinks`), and release checklists: [.agents/rules/release-and-qa.md](../.agents/rules/release-and-qa.md) and [.agents/skills/locara-release-check/SKILL.md](../.agents/skills/locara-release-check/SKILL.md)
