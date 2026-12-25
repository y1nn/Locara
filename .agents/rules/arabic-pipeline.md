---
trigger: glob
globs: "src/Locara.Core/Arabic/**, src/Locara.Core/Quality/ArabicInspection*.cs, src/Locara.Desktop/MainWindow.ArabicInspection*.cs"
---

# Locara Arabic Display & Inspection Invariants

1. **Atomic tag wrapping (`ArabicTextEngine`):** `<nobr>`, `<link>`, `<a>`, and rich-text/BBCode spans must remain non-breakable atomic spans during dynamic-programming wrapping.
2. **Directional isolation boundaries (`ArabicPreviewFormatter` & `ArabicInspection`):** Keep LRM `\u200E` grapheme-cluster isolation strictly in WPF `DisplayText` previews. `RawEngineOutput` and persisted translation targets must **never** contain injected directional marks.
3. **Explicit user approval for repairs:** `ArabicInspection` spacing/question-mark repair proposals are explicit single-draft edits and must **never** be auto-approved.
4. **Undo integrity (`ArabicInspectionHistory`):** Validate every undo record against project, scan, source, status, revision, and target fingerprint before applying rollback.
5. **Deterministic display group digests (`DisplayGroups.Digest`):** Always sort dictionary keys canonically so `OutputEvidence` build-settings hashes remain deterministic across runs.
