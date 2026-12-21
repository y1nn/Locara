# Locara — Maintainer & Developer Reference

Concise engineering reference for maintaining and extending **Locara** (`v1.10.0` development, December 2026).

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

## 2. Core Module Map (`src/Locara.Core/`)

All files remain in `namespace Locara.Core;` and are organized into domain subdirectories:

| Path | Responsibility |
|---|---|
| `Storage/Models.cs` | Core records, `Identity.SafePath`, `Identity.RequireNoLinks`, `ExtractionRule.FieldPatterns`, `LocaraPaths.UserDataDirectory` (`Locara` with `Locara2` fallback) |
| `Storage/ProjectStore.cs` / `Storage/ProjectSettings.cs` | SQLite WAL store (Schema v6, `bot_glossary`, persisted scene context, idempotent `units_path` index), `json_each`-accelerated editor/TM/resume queries, unified `FilteredUnits` & `FilteredUnitsPage`, + strongly-typed `ProjectSettings` accessor |
| `Storage/SharedTranslationMemory.cs` / `Storage/UsageLedger.cs` | Cross-project SQLite WAL translation memory (`%LOCALAPPDATA%\Locara\translation-memory.db`) with `json_each` batch lookup, `EstimatePrefill` dry-run & 100% prefill, plus per-project AI token/cost ledger & Anthropic cache discount helpers |
| `Discovery/Containers.cs` / `Discovery/Engines.cs` | `FolderContainer`, `ZipContainer` (AES-256), `PckContainer` (Godot `PCK v2/v3` up to 16 GiB); engine detection (`godot`, `rpgmaker`, `renpy`, `unity`, `unreal`, `gamemaker`, `generic`) & RPG Maker event command extraction |
| `Discovery/LocalizationProviders.cs` / `Discovery/LocaleClassifier.cs` | Unified `ILocalizationProvider` registry (`FormatMetadata`, content probing, streamed disk extraction) and BCP-47 / localization-directory `LocaleClassifier` |
| `Discovery/FieldSemantics.cs` / `Discovery/TextQualityClassifier.cs` / `Discovery/SchemaClusterer.cs` | Key semantic classifier, Layer 1 quality classifier & `HumanOnlyFilter`, and `FileSchemaCluster` structural template grouping |
| `Discovery/ContentCategoryClassifier.cs` | Zero-token, O(1)-per-unit local content category classifier (`DialogueAndSubtitles`, `UiAndSettings`, `LoreQuestsAndItems`, `GeneralOther`) powering project-wide CLI + Desktop category scope, Stage 2 selective translation, Stage 3 editor filter/badge, and `PreBuildQaGate` |
| `Discovery/TargetLanguageSlotService.cs` | Non-English target language slot discovery (`DiscoverFromPaths`, including neutral English template files in explicit localization directories with bare-locale-stem siblings), `O(n)` `TargetSlotPathIndex`, and sibling path resolution (`ResolveSiblingTargetPath`) for non-destructive secondary-language Arabic injection with clean English fallback |
| `Discovery/LocalizationScout.cs` / `Discovery/DeploymentAdvisor.cs` | Layer 2 token-budgeted AI schema analyzer with anti-hallucination validation + Layer 3 engine-aware deployment advisor |
| `Project/ProjectService.cs` / `Project/ProjectService.Scan.cs` / `Project/ProjectService.ScanPolicy.cs` / `Project/ProjectService.Build.cs` | Modularized source/package discovery, two-pass scan with composite `.uasset+.uexp` fingerprinting, implicit English template detection in explicit localization directories (auto-excluding locale-named and non-English-content siblings), unified `ClassifyScanErrors` & `ResolveTargetLanguageSlot`, file catalog & AI Scout application, Gettext `.pot -> .po` delivery, target language slot routing, and verified builds |
| `Project/BuildContext.cs` / `Project/EngineBuildHandlers.cs` | Short-lock `BuildDbSnapshot` loader, shared build context, decoupled engine-specific binary build handlers (Unity single & split TMP hosts, Unreal standalone/pak, Godot, GameMaker, loose/archive), and streamed deferred fallbacks |
| `Formats/Formats.cs` / `Formats/CatalogFormats.cs` / `Formats/StructuredTextFormats.cs` / `Formats/StarTruckerCatalog.cs` | Strict `TextEncodingHelper` (UTF-8/UTF-16LE/UTF-16BE BOM & EOL preservation, UTF-32/invalid-byte/legacy-encoding rejection, bounded `DecodeStreamStrict`) powering `JSON`/`JSONC`, `CSV`/`TSV`, `XML`/`XLIFF`, repeated-key `INI`, `YAML`, `TOML`, `.strings`, `Lua`, `LocalizationTextFormat` (`loc-txt`), `PO`/`POT`, `XLSX`, `Ren’Py`, and `StarTruckerCatalog` |
| `Engines/Unity/UnityI2Format.cs` | `UnityFsStream`, `UnitySerializedFile` (v17–v26 + external file references), `UnityI2Format`, `UnityArabicDisplayOptions`, generalized `UnityTmpArabicPatcher` (single-file & split `resources.assets` + `sharedassets*.assets` TMP 3.0/3.2 fallback prepend, stale pre-baked glyph/character/kerning table reset + multi-atlas enablement, runtime OpenType `'kern'` neutralization, SDF `_FaceDilate` boost) |
| `Engines/Unity/UnityBundleFormat.cs` / `Engines/Unity/UnityAssetsFormat.cs` | `Lz4Block`, `UnityFsBundle` (128 KiB block invariant), `UnityBundleFormat`, `UnityAddressablesCatalog` (`catalog.bin`/`catalog.json` CRC sync), and universal Unity `TextAsset` (`classId=49`) extractor/rewriter |
| `Engines/Unity/XUnityAutoTranslator.cs` / `Engines/Unity/UnityClassicRtlReflow.cs` / `Engines/Unity/UnityClassicRtlPlugin.cs` | `XUnityTranslationFormat` + `BepInEx/` overlay exporter; shared `netstandard2.0` + `net10.0` classic Unity multi-line Arabic RTL reflow engine (linked by `src/Locara.UnityRtlFix/`) + embedded MIT BepInEx 5 runtime plugin (`Locara.UnityRtlFix.dll`) |
| `Engines/Unreal/UnrealLocresFormat.cs` / `Engines/Unreal/UnrealStringTableFormat.cs` / `Engines/Unreal/UnrealPakCodec.cs` | Pure-C# UE4/UE5 `.locres` v0–v3 (UTF-16LE), standalone and split `.uasset` + `.uexp` `UStringTable` pairs (composite fingerprint & pair delivery), `.pak` v4–v12 reader/writer (None/Zlib/Gzip/LZ4/Oodle + AES-256 ECB), UE5 IoStore streaming `PatchExistingPak`, and `.ufont`/`.ttf` patching |
| `Engines/Godot/GodotTranslationFormat.cs` | Pure-C# Godot 3 & 4 `RSRC` and compressed `RSCC` (`FastLZ`, `Zlib/Deflate`, `Zstd`, `Gzip`) `.translation` (`OptimizedTranslation` / `PHashTranslation` with SMAZ + `Translation`) |
| `Engines/GameMaker/GameMakerDataWinFormat.cs` | Streamed GameMaker IFF `FORM` (`data.win` / `game.unx` / `game.ios`) `STRG` reader and rebuilder with structural human-string filtering and 128-byte aligned `TXTR`/`AUDO` pointer shifting; optional `gamemaker_shape_arabic` setting (default `false`) |
| `Arabic/ArabicTextEngine.cs` / `Arabic/ArabicPreviewFormatter.cs` / `Arabic/ArabicFontCatalog.cs` / `Arabic/StarTruckerDisplay.cs` | Standalone `ArabicTextEngine` (native Windows `icu.dll` Arabic shaping, UAX #9 BiDi, DP tag-safe `WrapArabicParagraph`, token validation), live in-game Arabic preview (`PreShaped` with LRM `\u200E` isolation in `DisplayText` only vs `Logical`), bundled OFL 1.1 fonts & bilingual font resolution, and thin `StarTruckerDisplay` wrapper |
| `Translation/Translation.cs` / `Translation/ApiProvider.Models.cs` / `Translation/ApiProvider.Tls.cs` / `Translation/ProviderCredentialScope.cs` / `Translation/ProviderErrorSanitizer.cs` / `Translation/LocalLlmPresets.cs` | Token masking/validation, origin-scoped credentials (`ProviderCredentialScope`), bounded allowlist HTTP/transport error classification & diagnostic sanitization (`ProviderErrorSanitizer`, `ProviderErrorKind`, `TimeoutException` vs `OperationCanceledException`, and backup diagnostic scrubbing), multi-turn `ChatTurn[]` API providers, Anthropic ephemeral prompt caching, `TokenUsage` (`CachedInputTokens`, `ReasoningTokens`, `ExtraThinkingTokens`), `SupportsCustomTemperature` reasoning-model guard, `ProviderOptions.TimeoutSeconds` per-request timeout, TLS/model discovery helpers, `LocalLlmPresets` (`Ollama` / `LM Studio` localhost presets), and `ProviderHttpException` honoring HTTP `Retry-After` |
| `Translation/PreRunCostEstimator.cs` / `Translation/TeamBatchPlanner.cs` / `Translation/ChatBridge.cs` / `Translation/ChatBridgeSession.cs` | Zero-telemetry pre-run token/USD estimator (`PreRunCostEstimator`: categories, Shared TM dry-run savings, `fast`/`team`/`smart` range, per-role routing, `$0.00` local endpoints, Anthropic cache discount) and legal copy-paste + `locara-agent-pack-v1` file-pack subscription bridge (`ChatBridge`: `PendingOnly` / `DraftsForReview` / `AllUnits`; batch-bound pack-unique wire IDs `bXXX-<fp>-i`, `PackId`/`BatchFingerprint`/`ScanVersion`/`ScannedPackage` correlation, strict reply/envelope/output-file/dual-location validation, and legacy `locara-agent-pack-v1` read compatibility) |
| `Translation/TranslationBots.cs` / `Translation/TranslationTeam.cs` / `Translation/TranslationTeam.Persistence.cs` / `Translation/TranslationTeam.Batch.cs` / `Translation/TranslationTeam.Preview.cs` | Autonomous 3-bot pipeline (`GameTermMiner`, `SceneLaneBuilder`, speaker-aware `SceneSessionState`, `LiveGlossary`, `LiveTranslationMemory`, `BotQualityGuard`, `SmartQaEvaluator`), persistent `WorldBrief` & `PlayerAddressMode`, `RouteCooldownGate`, `DraftRevision` resume protection, partial-batch salvage, graceful pause-after-batch (`drainAfterCurrentBatch`), pre-run `ScoutLoreOnlyAsync`, real-bot `PreviewSampleAsync`, `ApplyValidNoteSuggestions`/`CarryForwardNotes`, proactive `maxChars` hints, and single-pass guarded `ShortenLength` shortening |
| `Quality/PreBuildQaGate.cs` / `Quality/GlossaryConsistencyChecker.cs` / `Quality/UiLengthGuard.cs` | Pre-Build QA Gate (`issues` via `ClassifyScanErrors`, `glossary`, `pending`, `length` with `LengthOverflowUnitIds`), `CompiledGlossary` consistency audit & exact-match fixer, and UI length overflow guard |
| `Quality/GlossaryExchange.cs` / `Quality/LocaraPatchExchange.cs` / `Quality/ReviewExchange.cs` | Glossary JSON/CSV (`locara-glossary-v1`), `.locara-patch.json` (`locara-patch-v1`), and bilingual review exchange with bounded strict-encoding import decoding (`DecodeStreamStrict`) |
| `Deployment/PackageInstaller.cs` / `Deployment/PackageInstaller.Recovery.cs` / `Deployment/InstallationOverview.cs` / `Deployment/SteamTrialJournal.cs` / `Deployment/SteamLibrary.cs` / `Deployment/SteamGameTrial.cs` / `Deployment/StarTruckerTrial.cs` / `Deployment/GameRuntime.cs` | Explicit `InPlaceInstallHealth` / `InspectInPlaceStatus`, transactional `DeployInPlace` with SHA-256 backup/restore & companion `.uexp` support, Steam library discovery & auto-restore trials, and game runtime launch/monitor helpers |
| `Updates/AppUpdateChecker.cs` / `Updates/AppSelfUpdater.cs` | Quiet, opt-out GitHub Releases (`y1nn/Locara`) update checker (SemVer 2.0.0, zero telemetry) + SHA-256 verified standalone self-updater (`Locara-windows-x64.zip` download, swap + restart script) |

---

## 3. Critical Binary Invariants (Do Not Regress)

1. **Unity 6 / IL2CPP `data.unity3d` block size:** Every uncompressed LZ4 block except the final block MUST be exactly `128 KiB` (`131,072` bytes).
2. **Unity TMP OpenType `'kern'` neutralization:** Disable `m_enableKerning`, `m_GetFontFeaturesAtRuntime`, and neutralize the `'kern'` (`nrek`) active font feature inside `TMP Settings` (`UnityTmpArabicPatcher.TryPatchTmpSettings` in `Engines/Unity/UnityI2Format.cs`) so RTL kerning pairs never shift visually-reordered LTR Arabic glyphs.
3. **UE5 IoStore (`.pak` + `.utoc`):** Never rely on standalone `_P.pak` when a companion `.utoc` exists; use `UnrealPakCodec.PatchExistingPak` to stream-patch the base `.pak`.
4. **Unreal `.ufont` & `StringTable` (`.uasset` + `.uexp`):** Auto-detect `int32(len) + TTF + 4B` wrapper on UE5 `.ufont` entries vs UE4 raw TTF (`ArabicFontCatalog.ResolveForUnreal`). When rewriting split `UStringTable` `.uasset` + `.uexp` pairs, update `FObjectExport.SerialSize` in `.uasset` to match the exact `.uexp` payload length (`uexp.Length - 4`) before the `0x9E2A83C1` footer tag, and keep composite `.uasset+.uexp` fingerprinting aligned with standalone pair delivery and real on-disk SHA-256 install receipts.
5. **Godot `PCK v3` & `OptimizedTranslation`:** Preserve `dirBase` at end-of-file, `PACK_REL_FILEBASE`, bare vs `res://` path convention, and `hash_table` / `bucket.size` / `bucket.func` / `elem.key` untouched (`comp_size == uncomp_size`).
6. **Arabic TMP Wrapping:** `<nobr>`, `<link>`, and `<a>` must remain non-breakable atomic spans across wrapped lines (`Arabic/ArabicTextEngine.cs`).
7. **Zero game-specific hacks in new code:** Steam titles are used strictly for QA verification; all new engine pipelines must remain 100% general-purpose, and tracked files must never contain local paths, usernames, or credentials.
8. **GameMaker `data.win` / `game.unx` / `game.ios` `STRG`:** Stream chunk headers (never load `TXTR`/`AUDO` blobs into memory), keep unmodified `STRG` entries at their exact original offsets, patch shorter/equal edits in place, and append expanded edits with 128-byte alignment while shifting every downstream `TXTR`/`AUDO` pointer (fail fast on unknown post-`STRG` chunks). Only structurally human strings are extractable (never identifiers, resource names, shader code, or paths). Always verify the result via SHA-256 backup through the standard in-place install. Arabic is written as logical UTF-8 unless the optional `gamemaker_shape_arabic` project setting (default `false`) is enabled. This adds no SQLite schema change (still Schema v6).
