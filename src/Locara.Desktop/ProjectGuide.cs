namespace Locara.Desktop;

internal enum DeliveryStep { Recovery, Installed, Files, Review, Preview }

internal static class DeliveryGuide
{
    internal static bool NeedsRecovery(Locara.Core.InPlaceInstallHealth? health) => health is
        Locara.Core.InPlaceInstallHealth.ModifiedExternally or
        Locara.Core.InPlaceInstallHealth.RecoveryRequired or
        Locara.Core.InPlaceInstallHealth.DifferentDestination;

    internal static DeliveryStep Next(Locara.Core.InPlaceInstallHealth health, int approved, bool scanBlocked) => health switch
    {
        _ when NeedsRecovery(health) => DeliveryStep.Recovery,
        Locara.Core.InPlaceInstallHealth.Installed => DeliveryStep.Installed,
        _ when scanBlocked => DeliveryStep.Files,
        _ when approved == 0 => DeliveryStep.Review,
        _ => DeliveryStep.Preview
    };
}

internal enum NextAction { Source, Scan, Templates, Files, Issues, Drafts, Translate, ResumeTeam, ResumeBatch, Scope, Deploy }

internal readonly record struct ProjectGuide(
    bool HasSource, bool Scanned, bool Blocked, int Issues, bool Interrupted,
    bool ResumeBatch, int Pending, bool InScope, int Drafts, int Approved, bool NeedsTemplates = false)
{
    internal NextAction Next => this switch
    {
        { HasSource: false } => NextAction.Source,
        { Scanned: false } => NextAction.Scan,
        { Blocked: true } => NextAction.Files,
        { NeedsTemplates: true, Pending: 0, Drafts: 0, Approved: 0 } => NextAction.Templates,
        { Issues: > 0 } => NextAction.Issues,
        { Interrupted: true } when Pending > 0 || Drafts > 0 => NextAction.ResumeTeam,
        { ResumeBatch: true, Pending: > 0 } => NextAction.ResumeBatch,
        { Pending: > 0, InScope: true } => NextAction.Translate,
        { Drafts: > 0 } => NextAction.Drafts,
        { Pending: > 0 } => NextAction.Scope,
        { Approved: > 0 } => NextAction.Deploy,
        _ => NextAction.Files
    };
}

internal enum GuidedStep { Scan, Scope, Models, Translate, Review, Preview, Build, Verify, Recovery }

internal static class GuidedPath
{
    internal static GuidedStep Next(NextAction action, bool needsModel, bool recovery, bool previewOpened, bool hasOutput)
        => recovery ? GuidedStep.Recovery : action switch
        {
            NextAction.Scope => GuidedStep.Scope,
            NextAction.Translate or NextAction.ResumeTeam or NextAction.ResumeBatch
                => needsModel ? GuidedStep.Models : GuidedStep.Translate,
            NextAction.Issues or NextAction.Drafts => GuidedStep.Review,
            NextAction.Deploy when hasOutput => GuidedStep.Verify,
            NextAction.Deploy => previewOpened ? GuidedStep.Build : GuidedStep.Preview,
            _ => GuidedStep.Scan
        };
}
