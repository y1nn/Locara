# Locara — Maintainer & Developer Reference

Concise engineering reference for maintaining and extending **Locara** (`v1.6.2` baseline, December 2026).

---

## 1. Build, Test, CI & Publish Commands

- **SDK:** `.NET 10.0.404` pinned in [global.json](../global.json) (`TreatWarningsAsErrors=true`, `RestorePackagesWithLockFile=true`).
- **Build & Test (`342` xUnit tests):**
  ```powershell
  dotnet build -c Release -p:RestoreLockedMode=true
  dotnet test -c Release --no-build
  ```
- **Continuous Integration:** Automated privacy guard, locked NuGet restore, Release build, xUnit suite, and tagged archive packaging run in [`.github/workflows/ci.yml`](../.github/workflows/ci.yml).
- **Windows x64 Release Package (`Locara-windows-x64.zip` + `.sha256`):**
  ```powershell
  powershell -ExecutionPolicy Bypass -File scripts/Publish-Windows.ps1
  ```
  *(Pass `-Dotnet 'path\to\dotnet.exe'` if using a side-by-side .NET 10 SDK installation.)*

---

## 2. Core Module Map (`src/Locara.Core/`)

| File | Responsibility |
|---|---|
| `Models.cs` | Core records, `Identity.SafePath`, `Identity.RequireNoLinks`, `ExtractionRule.FieldPatterns`, `LocaraPaths.UserDataDirectory` (`Locara` with `Locara2` fallback) |
| `ProjectStore.cs` / `ProjectSettings.cs` | SQLite WAL store (Schema v6, including `bot_glossary` & persisted scene context), unified `FilteredUnits` & `FilteredUnitsPage` (exact `TotalCount` SQL `COUNT(*)` + category/ID-set slicing), + strongly-typed `ProjectSettings` accessor (`UnrealAesKey`, `GettextPoTarget`, `SelectedContentCategories`, `TargetLanguageSlot`, `UnityDisplayOptions`, scan state & file selections) |
| `LocalizationProviders.cs` / `LocaleClassifier.cs` | Unified `ILocalizationProvider` registry (`FormatMetadata`, content probing, streamed disk extraction) and BCP-47 / localization-directory `LocaleClassifier` (including locale matching, sibling path synthesis, and Arabic/native display labels) |
| `ContentCategoryClassifier.cs` | Zero-token, O(1)-per-unit local content category classifier (`DialogueAndSubtitles`, `UiAndSettings`, `LoreQuestsAndItems`, `GeneralOther`) with UI/settings overrides, guarded short opaque-ID dialogue detection, and game-key abbreviations powering Stage 2 selective translation, Stage 3 editor filter/badge, and `PreBuildQaGate` |
| `TargetLanguageSlotService.cs` | Non-English target language slot discovery (`DiscoverFromPaths`) and sibling path resolution (`ResolveSiblingTargetPath`) enabling non-destructive secondary-language Arabic injection with clean English fallback |
| `ProjectService.cs` / `ProjectService.Scan.cs` / `ProjectService.Build.cs` | Modularized source/package discovery, `DiscoverTargetLanguageSlots`, two-pass scan with secondary-locale & auxiliary lazy-skip, file catalog & AI Scout application, Gettext `.pot -> .po` delivery, target language slot build routing (loose/archive files with order-independent ZIP rewrites and `PackagePreview.SkippedUnroutableFiles` protection, Unity I2/Bundle, Unreal `.pak`, Godot `.translation`), Unity TMP/font patching, and verified builds |
| `Engines.cs` | Engine detection (`godot`, `rpgmaker`, `renpy`, `unity`, `unreal`, `gamemaker`, `generic`), `IsEngineInternalMetadata`, RPG Maker event command extraction |
| `Containers.cs` | `FolderContainer`, `ZipContainer` (AES-256), `PckContainer` (Godot `PCK v2` & `PCK v3`, up to 16 GiB) |
| `Formats.cs` / `CatalogFormats.cs` / `StructuredTextFormats.cs` | `JSON`/`JSONC`, `CSV`/`TSV`, `XML`/`XLIFF`, repeated-key `INI`, `YAML`, `TOML`, `.strings`, `Lua`, `LocalizationTextFormat` (`loc-txt`), `PO`/`POT`, `XLSX`, `Ren’Py`, `StarTruckerCatalog` |
| `FieldSemantics.cs` | Key semantic classifier (`LikelyHumanText` vs `LikelyTechnical`) & locator pattern normalizer (`/*/items/*/description`) |
| `SchemaClusterer.cs` | Groups structurally identical files into `FileSchemaCluster` templates for rule reuse & AI Scout |
| `TextQualityClassifier.cs` | Layer 1 value + key classifier (`Translatable`, `Mixed`, `AuxiliaryData`, `SecondaryLanguage`, `Technical`) and `HumanOnlyFilter` |
| `LocalizationScout.cs` | Layer 2 optional token-budgeted AI schema analyzer with strict anti-hallucination validation & usage logging |
| `DeploymentAdvisor.cs` | Layer 3 engine-aware deployment intelligence (Gettext `.pot -> .po`, Unity hardcoded -> `XUnity`, UE5 IoStore vs `_P.pak`, GameMaker `data.win` vs external files) |
| `UnityI2Format.cs` | `UnityFsStream`, `UnitySerializedFile` (v17–v26), `UnityI2Format`, `UnityArabicDisplayOptions` (wrap, scale, native RTL toggle, `ContrastBoost`), generalized `UnityTmpArabicPatcher` (TMP fallback prepend, runtime OpenType `'kern'` feature neutralization, SDF `_FaceDilate` boost) |
| `UnityBundleFormat.cs` | `Lz4Block`, `UnityFsBundle` (128 KiB block invariant), `UnityBundleFormat`, `UnityAddressablesCatalog` (`catalog.bin`/`catalog.json` CRC sync) |
| `UnityAssetsFormat.cs` | Universal Unity `TextAsset` (`classId=49`) extractor/rewriter (`resources.assets`, `sharedassets*.assets`, `data.unity3d`) |
| `XUnityAutoTranslator.cs` | `XUnityTranslationFormat` (`.txt` read/write) + `XUnityAutoTranslatorExporter` (`BepInEx/` overlay) |
| `ArabicTextEngine.cs` / `StarTruckerDisplay.cs` | Engine-agnostic `ArabicTextEngine` facade + native Windows `icu.dll` Arabic shaping, UAX #9 BiDi, and DP tag-safe `WrapArabicParagraph` (atomic `<nobr>`/`<link>`/`<a>` & BBCode `[tag]...[/tag]` spans) |
| `ArabicPreviewFormatter.cs` | Live In-Game Arabic Preview for the editor inspector card: 30/45/60-character box widths, `PreShaped` (visual order; LRM `\u200E` grapheme-cluster isolation only in `DisplayText`) vs `Logical` modes, `ExceedsBoxWidth` flag |
| `GameMakerDataWinFormat.cs` | Streamed GameMaker IFF `FORM` (`data.win` / `game.unx` / `game.ios`) `STRG` reader and rebuilder with structural human-string filtering and 128-byte aligned `TXTR`/`AUDO` pointer shifting; optional `gamemaker_shape_arabic` setting (default `false`) |
| `PreBuildQaGate.cs` | Pre-Build QA Gate: `issues` (blocking), `glossary`, `pending`, `length` (with `LengthOverflowUnitIds` separating critical `Overflow` vs mild `Warning` counts); auto-collapsing Packages-page card, direct-install confirm-dialog warnings, `length` editor filter & bot-shortening banner |
| `GlossaryExchange.cs` / `LocaraPatchExchange.cs` | Glossary JSON/CSV (`locara-glossary-v1`) and `.locara-patch.json` (`locara-patch-v1`) exchange; `PatchImportWindow` in `Locara.Desktop`; imports default to `imported` status, optional approve checkbox |
| `AppSelfUpdater.cs` | Verified in-app self-updater: SHA-256 verified `Locara-windows-x64.zip` download, swap + restart script, manual GitHub link always kept |
| `ArabicFontCatalog.cs` | Bundled OFL 1.1 Arabic fonts, Windows system fonts, custom `.ttf`/`.otf` import, `ResolveBilingual` / `ResolveForUnreal` / `ResolveContrastVariant`, OFL license writer |
| `UnrealLocresFormat.cs` | Pure-C# UE4/UE5 `.locres` v0–v3 reader/writer (UTF-16LE for Arabic) |
| `UnrealStringTableFormat.cs` | Pure-C# UE4/UE5 `UStringTable` `.uasset` (standalone and split `.uasset` + `.uexp` pairs) reader/writer |
| `UnrealPakCodec.cs` | Pure-C# `.pak` v4–v12 reader (None/Zlib/Gzip/LZ4/Oodle + AES-256 ECB encrypted index & payload decryption), v8/v11/v12 drop-in `*_Locara_P.pak` writer, UE5 IoStore streaming `PatchExistingPak`, `.locres` + `StringTable` `.uasset`/`.uexp` + bilingual `.ufont`/`.ttf` patcher |
| `GodotTranslationFormat.cs` | Pure-C# Godot 3 & 4 `RSRC` and compressed `RSCC` (`FastLZ`, `Zlib/Deflate`, `Zstd`, `Gzip`) `.translation` (`OptimizedTranslation` / `PHashTranslation` with SMAZ + `Translation`) |
| `Translation.cs` / `TranslationBots.cs` / `TranslationTeam.cs` | Token masking/validation, multi-turn `ChatTurn[]` API providers, `ArabicPromptPresets`, autonomous Lore & Glossary Bot (`GameTermMiner`), contiguous `SceneLaneBuilder` + rolling `SceneSessionState` + `LiveGlossary`, `SmartQaEvaluator` (with `UiLengthSeverity.Overflow` QA routing), proactive `maxChars` UI length hints, and single-pass guarded `ShortenLength` bot shortening |
| `SharedTranslationMemory.cs` / `GlossaryConsistencyChecker.cs` / `UiLengthGuard.cs` | Cross-project SQLite WAL translation memory (`%LOCALAPPDATA%\Locara\translation-memory.db`) with 100% prefill, post-translation manual glossary consistency audit & exact-match fixer, and UI length overflow guard |
| `UnityClassicRtlReflow.cs` / `UnityClassicRtlPlugin.cs` / `src/Locara.UnityRtlFix/` | Shared `netstandard2.0` + `net10.0` classic Unity multi-line Arabic RTL reflow engine + embedded MIT BepInEx 5 runtime plugin (`Locara.UnityRtlFix.dll`) with 1-click Stage 4 install/restore |
| `AppUpdateChecker.cs` | Quiet, opt-out GitHub Releases (`y1nn/Locara`) update checker with SemVer 2.0.0 comparison, strict URL validation, 5s timeout, and zero telemetry |
| `PackageInstaller.cs` / `SteamGameTrial.cs` / `StarTruckerTrial.cs` | SHA-256 verified in-place install/restore (supports newly added drop-in files & companion `.uexp` files) + Steam auto-restore trials |

---

## 3. Critical Binary Invariants (Do Not Regress)

1. **Unity 6 / IL2CPP `data.unity3d` block size:** Every uncompressed LZ4 block except the final block MUST be exactly `128 KiB` (`131,072` bytes).
2. **Unity TMP OpenType `'kern'` neutralization:** Disable `m_enableKerning`, `m_GetFontFeaturesAtRuntime`, and neutralize the `'kern'` (`nrek`) active font feature inside `TMP Settings` (`UnityTmpArabicPatcher.TryPatchTmpSettings` in `UnityI2Format.cs`) so RTL kerning pairs never shift visually-reordered LTR Arabic glyphs.
3. **UE5 IoStore (`.pak` + `.utoc`):** Never rely on standalone `_P.pak` when a companion `.utoc` exists; use `UnrealPakCodec.PatchExistingPak` to stream-patch the base `.pak`.
4. **Unreal `.ufont` & `StringTable` (`.uasset` + `.uexp`):** Auto-detect `int32(len) + TTF + 4B` wrapper on UE5 `.ufont` entries vs UE4 raw TTF (`ArabicFontCatalog.ResolveForUnreal`). When rewriting split `UStringTable` `.uasset` + `.uexp` pairs, update `FObjectExport.SerialSize` in `.uasset` to match the exact `.uexp` payload length (`uexp.Length - 4`) before the `0x9E2A83C1` footer tag.
5. **Godot `PCK v3` & `OptimizedTranslation`:** Preserve `dirBase` at end-of-file, `PACK_REL_FILEBASE`, bare vs `res://` path convention, and `hash_table` / `bucket.size` / `bucket.func` / `elem.key` untouched (`comp_size == uncomp_size`).
6. **Arabic TMP Wrapping:** `<nobr>`, `<link>`, and `<a>` must remain non-breakable atomic spans across wrapped lines.
7. **Zero game-specific hacks in new code:** Steam titles are used strictly for QA verification; all new engine pipelines must remain 100% general-purpose, and tracked files must never contain local paths, usernames, or credentials.
8. **GameMaker `data.win` / `game.unx` / `game.ios` `STRG`:** Stream chunk headers (never load `TXTR`/`AUDO` blobs into memory), keep unmodified `STRG` entries at their exact original offsets, patch shorter/equal edits in place, and append expanded edits with 128-byte alignment while shifting every downstream `TXTR`/`AUDO` pointer (fail fast on unknown post-`STRG` chunks). Only structurally human strings are extractable (never identifiers, resource names, shader code, or paths). Always verify the result via SHA-256 backup through the standard in-place install. Arabic is written as logical UTF-8 unless the optional `gamemaker_shape_arabic` project setting (default `false`) is enabled. This adds no SQLite schema change (still Schema v6).
