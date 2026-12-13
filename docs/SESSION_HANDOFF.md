# Locara — Maintainer & Developer Reference

Concise engineering reference for maintaining and extending **Locara** (`v1.8.2` baseline, December 2026).

### Changes in v1.8.2

- Keep the original project folder until all pending installations have been restored. Opening a project inspects its journal. An unreadable or ambiguous record blocks installation and receipt cleanup. The CLI command `restore <project> <receipt> [--destination <copy>]` checks the source identity and copy destination. Legacy copy receipts require the original package manifests and explicit destination. Project names alone cannot prove unique legacy ownership.
- Desktop defaults to a masked, session-only Unreal key for new sources. The CLI option `scan --aes-key` applies only to that scan. The separate `aes-key` command persists a key for the current source, and `--clear` removes it. Arguments can appear in shell history. Existing saved keys remain readable. Default backups omit saved keys and retain project text and paths.
- A new scan invalidates old bridge previews. Retry missing, stale or invalid rows after refresh. Import limits are 64 MiB and 500,000 data rows for review CSV, 128 MiB for an Agent Pack manifest, 500 entries per batch, 16 MiB per reply and 256 MiB for all replies.
- The GameMaker shaping option participates in preview freshness. QA counts approvals within the chosen categories. Synthetic tests cover mixed Unreal packages, interrupted deployment, scan isolation, bridge progress, cost planning, backup privacy and updater acknowledgement. Field checks remain for live Steam, Unity plugin lifecycle, packaged updates and nonstandard archives.

---

## 1. Build, Test, CI & Publish Commands

- **SDK:** `.NET 10.0.404` pinned in [global.json](../global.json) (`TreatWarningsAsErrors=true`, `RestorePackagesWithLockFile=true`).
- **Build & Test (`518` xUnit tests):**
  ```powershell
  dotnet restore Locara.slnx --locked-mode
  dotnet build Locara.slnx -c Release --no-restore -p:TreatWarningsAsErrors=true
  dotnet test Locara.slnx -c Release --no-build
  # Fast local iteration (skips 7 Slow scale tests):
  dotnet test Locara.slnx -c Release --no-build --filter "Category!=Slow"
  ```
- **Continuous Integration:** Automated privacy guard, locked NuGet restore, Release build, xUnit suite, and tagged archive packaging run in [`.github/workflows/ci.yml`](../.github/workflows/ci.yml).
- **Windows x64 Release Package (`Locara-windows-x64.zip` + `.sha256`):**
  ```powershell
  powershell -ExecutionPolicy Bypass -File scripts/Publish-Windows.ps1
  ```
  *(Pass `-Dotnet 'path\to\dotnet.exe'` if using a side-by-side .NET 10 SDK installation.)*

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
| `Formats/Formats.cs` / `Formats/CatalogFormats.cs` / `Formats/StructuredTextFormats.cs` / `Formats/StarTruckerCatalog.cs` | `JSON`/`JSONC`, `CSV`/`TSV`, `XML`/`XLIFF`, repeated-key `INI`, `YAML`, `TOML`, `.strings`, `Lua`, `LocalizationTextFormat` (`loc-txt`), `PO`/`POT`, `XLSX`, `Ren’Py`, `StarTruckerCatalog` |
| `Engines/Unity/UnityI2Format.cs` | `UnityFsStream`, `UnitySerializedFile` (v17–v26 + external file references), `UnityI2Format`, `UnityArabicDisplayOptions`, generalized `UnityTmpArabicPatcher` (single-file & split `resources.assets` + `sharedassets*.assets` TMP 3.0/3.2 fallback prepend, stale pre-baked glyph/character/kerning table reset + multi-atlas enablement, runtime OpenType `'kern'` neutralization, SDF `_FaceDilate` boost) |
| `Engines/Unity/UnityBundleFormat.cs` / `Engines/Unity/UnityAssetsFormat.cs` | `Lz4Block`, `UnityFsBundle` (128 KiB block invariant), `UnityBundleFormat`, `UnityAddressablesCatalog` (`catalog.bin`/`catalog.json` CRC sync), and universal Unity `TextAsset` (`classId=49`) extractor/rewriter |
| `Engines/Unity/XUnityAutoTranslator.cs` / `Engines/Unity/UnityClassicRtlReflow.cs` / `Engines/Unity/UnityClassicRtlPlugin.cs` | `XUnityTranslationFormat` + `BepInEx/` overlay exporter; shared `netstandard2.0` + `net10.0` classic Unity multi-line Arabic RTL reflow engine (linked by `src/Locara.UnityRtlFix/`) + embedded MIT BepInEx 5 runtime plugin (`Locara.UnityRtlFix.dll`) |
| `Engines/Unreal/UnrealLocresFormat.cs` / `Engines/Unreal/UnrealStringTableFormat.cs` / `Engines/Unreal/UnrealPakCodec.cs` | Pure-C# UE4/UE5 `.locres` v0–v3 (UTF-16LE), standalone and split `.uasset` + `.uexp` `UStringTable` pairs (composite fingerprint & pair delivery), `.pak` v4–v12 reader/writer (None/Zlib/Gzip/LZ4/Oodle + AES-256 ECB), UE5 IoStore streaming `PatchExistingPak`, and `.ufont`/`.ttf` patching |
| `Engines/Godot/GodotTranslationFormat.cs` | Pure-C# Godot 3 & 4 `RSRC` and compressed `RSCC` (`FastLZ`, `Zlib/Deflate`, `Zstd`, `Gzip`) `.translation` (`OptimizedTranslation` / `PHashTranslation` with SMAZ + `Translation`) |
| `Engines/GameMaker/GameMakerDataWinFormat.cs` | Streamed GameMaker IFF `FORM` (`data.win` / `game.unx` / `game.ios`) `STRG` reader and rebuilder with structural human-string filtering and 128-byte aligned `TXTR`/`AUDO` pointer shifting; optional `gamemaker_shape_arabic` setting (default `false`) |
| `Arabic/ArabicTextEngine.cs` / `Arabic/ArabicPreviewFormatter.cs` / `Arabic/ArabicFontCatalog.cs` / `Arabic/StarTruckerDisplay.cs` | Standalone `ArabicTextEngine` (native Windows `icu.dll` Arabic shaping, UAX #9 BiDi, DP tag-safe `WrapArabicParagraph`, token validation), live in-game Arabic preview (`PreShaped` with LRM `\u200E` isolation in `DisplayText` only vs `Logical`), bundled OFL 1.1 fonts & bilingual font resolution, and thin `StarTruckerDisplay` wrapper |
| `Translation/Translation.cs` / `Translation/ApiProvider.Models.cs` / `Translation/ApiProvider.Tls.cs` / `Translation/LocalLlmPresets.cs` | Token masking/validation, multi-turn `ChatTurn[]` API providers, Anthropic ephemeral prompt caching, `TokenUsage` (`CachedInputTokens`, `ReasoningTokens`, `ExtraThinkingTokens`), `SupportsCustomTemperature` reasoning-model guard, `ProviderOptions.TimeoutSeconds` per-request timeout, TLS/model discovery helpers, `LocalLlmPresets` (`Ollama` / `LM Studio` localhost presets), and `ProviderHttpException` honoring HTTP `Retry-After` |
| `Translation/PreRunCostEstimator.cs` / `Translation/TeamBatchPlanner.cs` / `Translation/ChatBridge.cs` / `Translation/ChatBridgeSession.cs` | Zero-telemetry pre-run token/USD estimator (`PreRunCostEstimator`: categories, Shared TM dry-run savings, `fast`/`team`/`smart` range, per-role routing, `$0.00` local endpoints, Anthropic cache discount) and legal copy-paste + `locara-agent-pack-v1` file-pack subscription bridge (`ChatBridge`: `PendingOnly` / `DraftsForReview` / `AllUnits`) |
| `Translation/TranslationBots.cs` / `Translation/TranslationTeam.cs` / `Translation/TranslationTeam.Persistence.cs` / `Translation/TranslationTeam.Batch.cs` / `Translation/TranslationTeam.Preview.cs` | Autonomous 3-bot pipeline (`GameTermMiner`, `SceneLaneBuilder`, speaker-aware `SceneSessionState`, `LiveGlossary`, `LiveTranslationMemory`, `BotQualityGuard`, `SmartQaEvaluator`), persistent `WorldBrief` & `PlayerAddressMode`, `RouteCooldownGate`, `DraftRevision` resume protection, partial-batch salvage, graceful pause-after-batch (`drainAfterCurrentBatch`), pre-run `ScoutLoreOnlyAsync`, real-bot `PreviewSampleAsync`, `ApplyValidNoteSuggestions`/`CarryForwardNotes`, proactive `maxChars` hints, and single-pass guarded `ShortenLength` shortening |
| `Quality/PreBuildQaGate.cs` / `Quality/GlossaryConsistencyChecker.cs` / `Quality/UiLengthGuard.cs` | Pre-Build QA Gate (`issues` via `ClassifyScanErrors`, `glossary`, `pending`, `length` with `LengthOverflowUnitIds`), `CompiledGlossary` consistency audit & exact-match fixer, and UI length overflow guard |
| `Quality/GlossaryExchange.cs` / `Quality/LocaraPatchExchange.cs` / `Quality/ReviewExchange.cs` | Glossary JSON/CSV (`locara-glossary-v1`), `.locara-patch.json` (`locara-patch-v1`), and bilingual review exchange |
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
