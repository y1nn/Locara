---
trigger: glob
globs: "src/Locara.Core/Translation/**, src/Locara.Core/Quality/ProjectEvidence.cs, src/Locara.Core/Deployment/OutputVerification.cs, src/Locara.Desktop/MainWindow.Evidence.cs, src/Locara.Desktop/MainWindow.Guided.cs"
---

# Locara Translation, Privacy & Evidence Guardrails

1. **Local-first & explicit transfer consent:** Never silently route local-only content to a cloud provider, never weaken `ProviderCredentialScope`, and always preserve explicit user transfer consent and revocation rechecks (`WorldMemory.Load`, failover consent).
2. **Role routing & failover (`TranslationTeam.*`):** Resolve effective specialist models (`TranslationModelForRow`) before cooldown comparisons on consented 503 failover, isolate shared failed routes via run-scoped `failedRoutes` tracking without duplicate spending, mask `fastMode` when `ReviewDrafts` is active, and preflight both `MaxRequests` and lower-bound character budgets before the first preview send.
3. **Sanitized diagnostics:** Sanitize provider errors and `team-live.log` failover entries; never log raw API keys, auth headers, or local user paths.
4. **Evidence & output verification (`ProjectEvidence`, `OutputVerification`):**
   - Preserve `OutputEvidence` v2 deterministic SHA-256 `Settings` digest (covering build-affecting options only — never keys, local paths, raw game text, or font bytes) alongside v1 legacy manifest compatibility.
   - Keep `ProjectEvidence.WriteReportFile` non-overwriting (`FileMode.CreateNew`, UTF-8) and keep manual appearance observations clearly user-attributed without promoting automated checks.
   - Keep `MainWindow.Guided.cs` non-blocking (off the WPF dispatcher), backed by `ProjectService.HasCurrentFinalOutput` and `DeliveryGuide.NeedsRecovery` without auto-restore.
