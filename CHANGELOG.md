# Changelog

## 2.1.0

- Add bilingual Arabic/English engine capability summaries, `DeploymentAdvisor` guidance for Source and Creation engines, and explicit player-package format whitelisting so unsupported resources remain on the manual workflow.
- Improve Studio discoverability and stability with quick links to Role Models, World Memory, Project Guide, and Evidence Report; immediate empty-state refresh when toggling UI language; thread-safe `UnityRtlFixPlugin` patching; and read-only SQLite opening (`ProjectStore.OpenReadOnly` + `busy_timeout`) for non-mutating inspection.
- Expand the headless CLI (`coverage`, `qa-gate`, `verify`, `evidence`, `team`, `--strict` exit code `3`, and `build` persisting `LastOutput`) via `CliParser`, backed by automated CLI subprocess tests and pure-C# Desktop UI logic tests (`ThemePalette`, `StudioViewFormatting`).
- Consolidate internal Core architecture without changing public behavior: unify `UnityFsCodec` (`UnityFsFormat`, `UnityFsBundle`, `UnityFsStream` preserving the `128 KiB` interior LZ4 block invariant), separate `UnitySerializedFile` and `UnityTmpArabicPatcher`, and extract `IAiProviderAdapter` wire adapters (`openai-compatible`, `deepseek`, `gemini`, `anthropic`, `azure`) with contract tests.

## 2.0.0

- Add a nine-step guided workflow (`Project guide`) with live project counts, core final-output freshness checks (`HasCurrentFinalOutput`), recovery precedence (`ModifiedExternally`, `RecoveryRequired`, `DifferentDestination`) without auto-restore, and visible `Fast` / `Balanced` / `Professional` speed presets (`SpeedMode`).
- Add optional per-role model routing (`UiModel`, `DialogueModel`, `RecoveryModel`, alongside discovery and review) with effective specialist model resolution on consented 503 failover, sanitized transfer logging, shared failed-route lane isolation, and upfront request and lower-bound character preflight in sample previews.
- Add paginated Arabic inspection and repair history with logical/pre-shaped display diagnostics, glyph coverage checks, explicit single-draft spacing/question-mark proposals (never auto-approved), and fingerprint-guarded selective undo.
- Add loose Source KeyValues 1 (`resource/*_<locale>.txt` with `gameinfo.txt`) and Creation Engine UTF-8 string table (`.strings`, `.dlstrings`, `.ilstrings` with `.esm/.esp/.esl`) support with independent output verification checks.
- Add read-only project evidence capture and non-overwriting UTF-8 text report export (`FileMode.CreateNew`), user-attributed manual appearance observations for valid current outputs when ID mapping is unavailable, and versioned (`OutputEvidence` v2) deterministic build-settings digest tracking with legacy v1 compatibility.

## 1.10.0

- Inspect package candidates and drill down to resources, languages, tables and keys. Compare a quick inventory with a deeper read without changing the saved selection.
- Review dialogue structure and possible meaning changes side by side. Preview and selectively save spacing repairs as drafts, dismiss them or undo a save in the open review.
- Add source-specific speaker, relationship, style, place, terminology and event notes. Sharing matching notes with team and sample providers is opt-in.
- Measure a local model using synthetic requests. Compare latency, throughput, failures and stability before choosing workers and batch size.
- Verify new output against a saved build and current translations. Check installation, recovery and restoration independently of file read-back and runtime appearance.

## 1.9.1

- Show saved, unresolved, skipped, unavailable, flagged and approved lines for the saved session. Compare its categories with the current selection before resuming.
- Retry only eligible missing lines after an incomplete run. Keep saved work and manual edits, split difficult batches within the request budget and ask before resending interrupted requests with unknown delivery.
- Distinguish model capacity, context limits, rate limits and connection failures. Show worker adjustments and localized recovery guidance.
- Build a draft preview on demand. A failed preview can be retried without running translation again.

## 1.9.0

- Reject player language choices with identical file changes. Explain missing or corrupt packages and keep verified restoration available. Label installer controls for assistive technology.
- Stage XUnity exports before publishing and roll back old patch renames if a later file is locked. Bound provider response reads, including responses without a reliable content length.
- Offer previous projects when both Studio profiles exist. Confirm automatic approvals in Chat Bridge and hold ambiguous shared memory matches, changed numbers or links, and overflowing labels for review.

- Show available replacement languages in Studio, remember the project selection, and confirm changes to an installed translation. The standalone player installer can switch between included languages after checking the matching installation and backups.
- Select a separate language for a diagnostic build and record the choice in the diagnostic reports.

- Check local executable fingerprints, duplicate game folders and animated text indicators. Inspect font metrics and compare Arabic rendering examples without modifying game executables.
- Create separate diagnostic builds with temporary samples and numbered font resources where supported. Apply optional per-source text rules and font overrides while keeping existing line overrides.
- Export sequential Agent Pack instructions with an optional offline Python validator. Check placeholders and rich-text sequences during native import and warn about manual line breaks.

- Select one or more replacement languages at export. Setup checks compatibility, detects existing translations, verifies installed files and shows which in-game language to select.

- Keep standalone installer backups separate from Studio profiles so a new installation cannot hide earlier projects.

- Share one ZIP with players on Windows x64. The offline Arabic and English installer verifies required resources and keeps a separate recovery journal for each destination.
- Exchange approved text with other translators using the existing `.locara-patch.json` format. Review counts before import, fill gaps by default and confirm replacement of existing translations.
- Locara Studio opens in Simple mode and offers advanced provider routing. Both modes support Arabic and English interfaces and Arabic translation.
- Preview a sample, check the estimated budget, resume interrupted batches and review flagged drafts. Editor tools include backup, page approval and CSV review.
- Preserve scan diagnostics, including missing Ren’Py templates, and apply Scout rules transactionally.
- Recheck installation recovery before writing. Verify the destination and preserve backups when a receipt is missing.
- Remove saved profile keys on opt-out. Pass Unicode paths to the Windows updater using the process environment.
- Keep Arabic logical by default in Unreal. Choose subtitle and speaker shaping or all-text shaping, left-anchor UI labels and override selected groups at build time.
- Review experimental call and speaker matches locally. Detection is off by default and respects manual overrides.
- Recheck previously detected Unreal patch paths before replacement or removal. A cleanup warning is separate from the result of a completed installation.
- Preserve source encodings, isolate font previews and map imported agent responses to their intended batches.
- Synchronize the desktop, core, CLI and Unity plugin versions. Include full third-party notices in the Windows ZIP.

## 1.8.2

Added installation recovery, scoped scans, session keys and startup acknowledgement for updates.
