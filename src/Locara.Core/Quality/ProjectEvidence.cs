namespace Locara.Core;

public enum AppearanceObservation { Untested, LooksCorrect, IssuesObserved }

public sealed record CoverageEvidence(ScanCoverageMode Mode, bool SavedScan, bool Inaccessible, int Resources,
    int Inspected, int Keys, int Selected, int Excluded, int Duplicates, int Unreadable, int Unknown, bool Limited)
{
    internal static CoverageEvidence From(ScanCoverageReport scan)
    {
        var resources = scan.Resources;
        var keys = resources.SelectMany(r => r.Keys).ToArray();
        return new(scan.Mode, scan.HasSavedScan, scan.PackageIssue != null, resources.Count,
            resources.Count(r => r.Inspected), keys.Length,
            keys.Count(k => k.Reason == ScanCoverageReason.SavedSelection),
            keys.Count(k => k.Reason == ScanCoverageReason.SavedExclusion),
            keys.Count(k => k.Reason == ScanCoverageReason.Duplicate),
            resources.Count(r => r.Reason is ScanCoverageReason.Encrypted or ScanCoverageReason.Unreadable),
            resources.Count(r => r.Reason is ScanCoverageReason.UnknownFormat or ScanCoverageReason.Unsupported
                or ScanCoverageReason.NestedContainer or ScanCoverageReason.Indexed),
            scan.SavedKeysLimited || scan.UndisplayedResources != 0 ||
            resources.Any(r => r.UndisplayedKeys != 0 || r.Reason == ScanCoverageReason.Budget));
    }
}

public sealed record DraftEvidence(int Active, int Saved, int Approved, int Pending, TeamOutcome? Session);
public sealed record QualityEvidence(int ScanErrors, int Tokens, int Glossary, int Length, int Flagged, int Dialogue);

/// <summary>One read transaction over the project. Files are inspected at capture time.
/// No paths, model identities, unit IDs, source text or translations enter the export.</summary>
public sealed record ProjectEvidence(DateTimeOffset CapturedUtc, CoverageEvidence? Coverage, DraftEvidence? Drafts,
    QualityEvidence? Quality, OutputVerification? Output)
{
    public bool CanObserve => Coverage is { SavedScan: true, Inaccessible: false } && Drafts != null &&
        Output is { Stale: false, Build: OutputCheck.Passed, Paths: OutputCheck.Passed, ReadBack: OutputCheck.Passed,
            ApprovedIds: not OutputCheck.Failed, Encoding: not OutputCheck.Failed,
            Expected: > 0, ManifestSha256: not null };

    public static void WriteReportFile(string filePath, string content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(content);
        using var stream = new FileStream(filePath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(content);
    }

    public static ProjectEvidence Capture(string project, ScanCoverageMode mode = ScanCoverageMode.Quick,
        string? password = null, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        using var store = ProjectStore.OpenReadOnly(project);
        store.Execute("BEGIN");
        try
        {
            var service = new ProjectService(store);
            var settings = new ProjectSettings(store);
            CoverageEvidence? coverage = null;
            if (settings.Source.Length > 0)
            {
                try { coverage = CoverageEvidence.From(service.InspectScanCoverage(mode, cancellation)); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException
                    or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    coverage = new(mode, false, true, 0, 0, 0, 0, 0, 0, 0, 0, false);
                }
            }

            DraftEvidence? drafts = null;
            QualityEvidence? quality = null;
            if (settings.Source.Length > 0 && settings.Source == settings.ScannedSource)
            {
                var team = new TranslationTeam(store);
                var outcome = team.Latest is { } plan && plan.Package == settings.ScannedPackage &&
                    plan.Engine == settings.ScannedEngine ? team.Summary(plan).Outcome : null;
                int active = 0, saved = 0, approved = 0, pending = 0;
                foreach (var row in store.Query("SELECT status,target FROM units WHERE active=1",
                    r => (Status: r.GetString(0), HasText: !string.IsNullOrWhiteSpace(r.GetString(1)))))
                {
                    cancellation.ThrowIfCancellationRequested();
                    active++;
                    if (row.Status == "pending") pending++;
                    if (!row.HasText || row.Status is not ("approved" or "translated" or "imported")) continue;
                    saved++;
                    if (row.Status == "approved") approved++;
                }
                drafts = new(active, saved, approved, pending, outcome);
                var review = WorkflowReview.Read(store, cancellation);
                var qa = review.Quality;
                quality = new(qa.BlockingScanErrors.Count, qa.TokenErrors.Count, qa.GlossaryViolations.Count,
                    qa.LengthWarnings.Count, review.Reasons.Count,
                    review.Reasons.Values.Count(reason => (reason &
                        (ReviewReason.DialogueStructure | ReviewReason.DialogueMeaning)) != 0));
            }
            cancellation.ThrowIfCancellationRequested();
            var output = store.LastOutput is { Length: > 0 } directory
                ? service.VerifyOutput(directory, password, cancellation) : null;
            return new(DateTimeOffset.UtcNow, coverage, drafts, quality, output);
        }
        finally { store.Execute("ROLLBACK"); }
    }

    public string Render(bool arabic, AppearanceObservation observation = AppearanceObservation.Untested)
    {
        string L(string ar, string en) => arabic ? ar : en;
        string Check(OutputCheck check) => check switch
        {
            OutputCheck.Passed => L("نجح", "passed"),
            OutputCheck.Review => L("يتطلب مراجعة", "review"),
            OutputCheck.Failed => L("فشل", "failed"),
            _ => L("لم يُختبر", "untested")
        };
        var report = new System.Text.StringBuilder();
        void Line(string ar, string en) => report.AppendLine(L(ar, en));
        void Heading(string ar, string en) { report.AppendLine(); Line(ar, en); }
        Line($"تقرير أدلة Locara  ·  {CapturedUtc:O}", $"Locara evidence report  ·  {CapturedUtc:O}");
        Heading("١  تغطية الفحص", "1  Scan coverage");
        if (Coverage is not { } c) Line("لم يُحدّد مصدر.", "No source selected.");
        else
        {
            if (c.Inaccessible) Line("تعذّر فحص المصدر المحدد بالكامل.", "Selected source could not be fully inspected.");
            if (!c.SavedScan) Line("لا يوجد فحص محفوظ مطابق لهذا الاختيار.", "No matching saved scan for this selection.");
            if (c.Mode == ScanCoverageMode.Quick)
                Line("سريع، من الفهرس والفحص المحفوظ دون إعادة استخراج.", "Quick inventory and saved scan, no fresh extraction.");
            else Line("فحص معمّق ضمن حدود الموارد.", "Deep inspection within resource limits.");
            Line($"الموارد المعروضة {c.Resources} · فُحص الآن {c.Inspected} · تعذّرت قراءتها {c.Unreadable} · غير محسومة {c.Unknown}",
                $"Resources shown {c.Resources} · inspected now {c.Inspected} · unreadable {c.Unreadable} · unknown or unexamined {c.Unknown}");
            Line($"المفاتيح الظاهرة {c.Keys} · محددة {c.Selected} · مستبعدة {c.Excluded} · مكررة {c.Duplicates}",
                $"Visible keys {c.Keys} · selected {c.Selected} · excluded {c.Excluded} · duplicate {c.Duplicates}");
            if (c.Limited) Line("نتائج جزئية بسبب حدود الفحص.", "Partial counts due to inspection limits.");
        }
        Line("إجمالي نصوص التطبيق غير معروف.", "Total application text is unknown.");
        Heading("٢  إنجاز المسودات في آخر فحص محفوظ", "2  Draft completion in the last saved scan");
        if (Drafts is not { } d) Line("لا يوجد فحص محفوظ للمصدر الحالي.", "No saved scan for the current source.");
        else
        {
            Line($"نص محفوظ {d.Saved} من {d.Active} · منه معتمد {d.Approved} · قيد الانتظار {d.Pending} · دون نص مؤهل {d.Active - d.Saved}",
                $"Saved targets {d.Saved} of {d.Active} · approved subset {d.Approved} · pending {d.Pending} · without qualifying text {d.Active - d.Saved}");
            if (d.Session is { } run)
                Line($"آخر جلسة مطابقة {run.Translated} من {run.Eligible} · غير منجزة {run.Unresolved} · متخطاة {run.Skipped} · قديمة {run.Stale}",
                    $"Latest matching session {run.Translated} of {run.Eligible} · unresolved {run.Unresolved} · skipped {run.Skipped} · stale {run.Stale}");
        }
        Heading("٣  فحوص الجودة الآلية", "3  Automated quality checks");
        if (Quality is { } q)
        {
            Line($"أخطاء الفحص {q.ScanErrors} · الرموز {q.Tokens} · المسرد {q.Glossary} · الطول {q.Length}",
                $"Scan errors {q.ScanErrors} · tokens {q.Tokens} · glossary {q.Glossary} · length {q.Length}");
            Line($"سطور للمراجعة {q.Flagged} · منها حوار {q.Dialogue}. يلزم التحقق من المعنى يدويًا.",
                $"Flagged lines {q.Flagged} · dialogue subset {q.Dialogue}. Meaning still requires human review.");
        }
        else Line("لم تُفحص.", "Untested.");
        Heading("٤  التحقق من آخر حزمة مسجلة", "4  Last recorded package verification");
        if (Output is not { } o) Line("لا توجد حزمة مسجلة.", "No recorded output.");
        else
        {
            if (o.ManifestSha256 != null) report.AppendLine($"SHA-256  {o.ManifestSha256}");
            Line(o.Final switch { true => "إصدار معتمد", false => "معاينة", _ => "نوع غير مؤكد" },
                o.Final switch { true => "Final build", false => "Preview build", _ => "Unconfirmed build type" });
            if (o.Stale) Line("الحزمة لا تطابق حالة المشروع الحالية.", "Stale package for the current project.");
            void Result(string ar, string en, OutputCheck check) => report.AppendLine($"{L(ar, en)} · {Check(check)}");
            Result("البناء", "Build", o.Build);
            Result("المسارات", "Paths", o.Paths);
            Result("إعادة القراءة", "Read-back", o.ReadBack);
            Result("تطابق المعرّفات", "ID match", o.ApprovedIds);
            if (o.Expected > 0)
                Line($"تطابق {o.Matched} من {o.Expected} · المعتمد المتوقع {o.Approved}",
                    $"Matched {o.Matched} of {o.Expected} · expected approved {o.Approved}");
            Result("الترميز", "Encoding", o.Encoding);
            Result("الخطوط", "Fonts", o.Fonts);
            Result("اتجاه مختلط", "Mixed direction", o.MixedDirection);
            Result("التعارضات", "Conflicts", o.Conflicts);
            Result("التثبيت", "Installation", o.Installation);
            Result("التراجع", "Rollback", o.Rollback);
            Result("الاستعادة", "Restoration", o.Restoration);
        }
        Heading("٥  المظهر داخل التطبيق", "5  In-application appearance");
        Line("لم يُختبر تلقائيًا. المعاينة المحلية لا تثبت صحة العرض داخل التطبيق.",
            "Automatic runtime test unperformed. Local preview cannot establish in-application appearance.");
        report.AppendLine((CanObserve ? observation : AppearanceObservation.Untested) switch
        {
            AppearanceObservation.LooksCorrect => L("ملاحظة المستخدم لهذه الحزمة · العرض سليم", "User observation for this package · looks correct"),
            AppearanceObservation.IssuesObserved => L("ملاحظة المستخدم لهذه الحزمة · توجد مشكلات", "User observation for this package · issues observed"),
            _ => L("التجربة اليدوية · لم تُختبر", "Manual appearance · untested")
        });
        return report.ToString();
    }
}
