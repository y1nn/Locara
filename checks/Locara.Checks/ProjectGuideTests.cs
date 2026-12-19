using Locara.Desktop;
using Xunit;

namespace Locara.Checks;

public class ProjectGuideTests
{
    private static ProjectGuide Pending => new(true, true, false, 0, false, false, 12, true, 0, 0);

    [Fact]
    public void MissingSourcePrecedesScan() => Assert.Equal(NextAction.Source, (Pending with { HasSource = false, Scanned = false }).Next);

    [Fact]
    public void StaleSourceNeedsScan() => Assert.Equal(NextAction.Scan, (Pending with { Scanned = false, Issues = 3 }).Next);

    [Fact]
    public void BlockedScanPrecedesEditor() => Assert.Equal(NextAction.Files, (Pending with { Blocked = true, Issues = 1 }).Next);

    [Fact]
    public void IssuesPrecedeResume() => Assert.Equal(NextAction.Issues, (Pending with { Interrupted = true, Issues = 1 }).Next);

    [Fact]
    public void InterruptedTeamPrecedesSingleBatch() => Assert.Equal(NextAction.ResumeTeam, (Pending with { Interrupted = true, ResumeBatch = true }).Next);

    [Fact]
    public void ResumeIsReachableWithPendingWork() => Assert.Equal(NextAction.ResumeBatch, (Pending with { ResumeBatch = true }).Next);

    [Fact]
    public void PendingOpensOptions() => Assert.Equal(NextAction.Translate, Pending.Next);

    [Fact]
    public void DoNotExpandExcludedCategories() => Assert.Equal(NextAction.Scope, (Pending with { InScope = false, Approved = 4 }).Next);

    [Fact]
    public void ReviewDraftsBeforeChangingScope() => Assert.Equal(NextAction.Drafts, (Pending with { InScope = false, Drafts = 2 }).Next);

    [Fact]
    public void ReadyOnlyWithApprovals() => Assert.Equal(NextAction.Deploy, (Pending with { Pending = 0, Approved = 3 }).Next);

    [Fact]
    public void EmptyScanStaysOnFiles() => Assert.Equal(NextAction.Files, (Pending with { Pending = 0 }).Next);

    [Fact]
    public void MissingRenpyTemplatesRoutesToTemplatesWhenNoWorkExists()
    {
        Assert.Equal(NextAction.Templates, (Pending with { Pending = 0, NeedsTemplates = true }).Next);
        Assert.Equal(NextAction.Files, (Pending with { Pending = 0, Blocked = true, NeedsTemplates = true }).Next);
    }

    [Fact]
    public void CompletedApprovedProjectAdvancesToDeployEvenWithInterruptedSession()
    {
        Assert.Equal(NextAction.Deploy, (Pending with { Interrupted = true, Pending = 0, Drafts = 0, Approved = 50 }).Next);
        Assert.Equal(NextAction.ResumeTeam, (Pending with { Interrupted = true, Pending = 5, Drafts = 0, Approved = 50 }).Next);
        Assert.Equal(NextAction.ResumeTeam, (Pending with { Interrupted = true, Pending = 0, Drafts = 2, Approved = 50 }).Next);
    }
}
