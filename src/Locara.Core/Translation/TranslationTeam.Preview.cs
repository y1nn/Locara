namespace Locara.Core;

public sealed record ScoutLoreResult(string WorldBrief, Dictionary<string, string> DiscoveredTerms,
    int MinedCandidateCount, TokenUsage Tokens);

public sealed record SamplePreviewItem(string UnitId, string Section, string Source, string Target,
    bool QaPassed, string QaNote, bool Saved);

public sealed record SamplePreviewResult(IReadOnlyList<SamplePreviewItem> Items, TokenUsage Tokens, int Requests);

public sealed partial class TranslationTeam
{
    public async Task<ScoutLoreResult> ScoutLoreOnlyAsync(IEnumerable<Unit> selection, ProviderOptions options,
        TeamSettings settings, IReadOnlyDictionary<string, ProviderOptions>? profiles = null,
        Func<TeamRequest, CancellationToken, Task<StructuredResponse>>? send = null,
        CancellationToken cancellation = default)
    {
        RequireScan(store);
        cancellation.ThrowIfCancellationRequested();
        using var requestLock = new TranslationRunner(store).LockRequests();
        var plan = CreatePreviewPlan(options, settings);
        var active = store.UnitsByExactIds(selection.Select(unit => unit.Id).ToArray())
            .Where(unit => !string.IsNullOrWhiteSpace(unit.Source)).ToArray();
        var pending = active.Where(unit => unit.Status == "pending").ToArray();
        var rows = pending.Length > 0 ? pending : active;
        if (rows.Length == 0) return new("", [], 0, new());

        var batches = rows.GroupBy(SectionName)
            .Select((group, index) => new TeamBatch(index + 1, group.Key,
                group.Select(unit => new TeamRow(unit.Id, unit.Revision, unit.Source, unit.Context)).ToArray()))
            .ToArray();
        plan = plan with { Batches = batches };
        var sections = batches.Select(batch => new
        {
            id = $"section-{batch.Id - 1}",
            name = batch.Section,
            rows = batch.Rows.Length,
            sample = string.Join(" | ", batch.Rows.Take(3).Select(row => row.Source[..Math.Min(row.Source.Length, 120)]))
        }).ToArray();
        var minedTerms = GameTermMiner.ExtractRecurringTerms(plan.Batches, plan.Glossary, maxTerms: 40);
        ValidateRoleModels(settings, CollectSecrets(options, profiles));
        var route = ResolveRoute(settings, options, NormalizeProfiles(profiles), 0, "supervisor");
        var request = Request(plan, route, 0, "supervisor", new
        {
            sections,
            workers = new[] { 1 },
            glossary = plan.Glossary,
            minedTerms = minedTerms.Select(term => new
            {
                term = term.Term, hits = term.Count, speaker = term.IsSpeaker ? (bool?)true : null, sample = term.Sample
            })
        });
        CheckPreviewBudget(options, request, 0, 0);
        var response = await SendPreviewRequestAsync(plan, route, request, send, 0.2, cancellation);
        var (_, worldBrief, discoveredTerms) = ParseSupervisorResponse(response.Content,
            sections.Select(section => (section.id, section.name)).ToArray(), plan.Workers);

        cancellation.ThrowIfCancellationRequested();
        RequireScope(store, plan);
        var glossary = new LiveGlossary(store.Glossary());
        var accepted = glossary.TryAddBotTerms(discoveredTerms, isAuthoritative: true);
        store.SaveBotTerms(accepted, "lore-bot", overwrite: true);
        if (worldBrief.Length > 0)
        {
            store.Execute("BEGIN IMMEDIATE");
            try
            {
                RequireScope(store, plan);
                new ProjectSettings(store).WorldBrief = worldBrief;
                store.Execute("""
                    UPDATE team_runs SET world_brief=$brief
                    WHERE id=(SELECT id FROM team_runs WHERE scope=$scope ORDER BY active DESC, rowid DESC LIMIT 1)
                    """, ("$brief", worldBrief), ("$scope", plan.Scope));
                store.Execute("COMMIT");
            }
            catch { store.Execute("ROLLBACK"); throw; }
        }

        return new(worldBrief, accepted, minedTerms.Count, response.Tokens);
    }

    public async Task<SamplePreviewResult> PreviewSampleAsync(IEnumerable<Unit> candidateUnits, ProviderOptions options,
        TeamSettings settings, int sampleCount = 3, bool saveDrafts = true, bool approveSaved = false,
        IReadOnlyDictionary<string, ProviderOptions>? profiles = null,
        Func<TeamRequest, CancellationToken, Task<StructuredResponse>>? send = null,
        CancellationToken cancellation = default)
    {
        RequireScan(store);
        cancellation.ThrowIfCancellationRequested();
        using var requestLock = new TranslationRunner(store).LockRequests();
        var plan = CreatePreviewPlan(options, settings);
        var pending = store.UnitsByExactIds(candidateUnits.Select(unit => unit.Id).ToArray())
            .Where(unit => unit.Status == "pending").ToArray();
        var preferred = pending.Where(unit => IsNonTrivialSample(unit, plan.Engine)).ToArray();
        var sample = preferred.DistinctBy(unit => ContentCategoryClassifier.Classify(
                unit.Path, unit.Locator, unit.Context, unit.Source, plan.Engine))
            .Concat(preferred.DistinctBy(SectionName)).Concat(preferred).Concat(pending)
            .DistinctBy(unit => unit.Id).Take(Math.Clamp(sampleCount, 1, 10)).ToArray();
        if (sample.Length == 0) return new([], new(), 0);

        var sections = sample.ToDictionary(unit => unit.Id, SectionName);
        var rows = sample.Select(unit => PreviewRow(unit, plan.Engine)).ToArray();
        var batch = new TeamBatch(1, string.Join(" | ", sections.Values.Distinct()), rows);
        plan = plan with { Batches = [batch] };
        var profileMap = NormalizeProfiles(profiles);
        var project = new ProjectSettings(store);
        string promptSuffix = "\n" + ProjectSettings.DescribePlayerAddressRule(project.PlayerAddress)
            + "\nتجنّب الصياغات المترجمة حرفياً مثل «تم + المصدر» و«يقوم بـ + المصدر»، واكتب أزرار القوائم بصيغة المصدر مثل «حفظ / خروج»، والتزم بعلامات الترقيم العربية «، ؟ ؛».";
        if (project.WorldBrief is { Length: > 0 } brief)
            promptSuffix += "\nبطاقة عالم اللعبة والشخصيات\n" + brief;
        var glossary = new LiveGlossary(plan.Glossary, store.BotGlossary());
        var session = new SceneSessionState();
        var drafts = rows.Where(row => string.IsNullOrWhiteSpace(row.Source))
            .ToDictionary(row => row.Id, row => row.Source);
        var textRows = rows.Where(row => !drafts.ContainsKey(row.Id)).ToArray();
        TokenUsage tokens = new();
        int requests = 0;

        ValidateRoleModels(settings, CollectSecrets(options, profileMap));
        int characters = 0;
        var groups = TranslationGroups(plan, new Work(), textRows, 1, options, profileMap).ToArray();
        // Full review always needs a further call. Smart review depends on the translated text.
        int requiredCalls = groups.Length + (groups.Length > 0 && !settings.FastMode && !settings.SmartReview ? 1 : 0);
        var emptyMemory = new WorldMemory(plan.Scope, false, []);
        long minTotalChars = 0;
        foreach (var group in groups)
        {
            var minRequest = BuildBatchRequest(emptyMemory, plan, batch, new Work(), group.ToArray(), 1, translate: true,
                "", promptSuffix, session, null, glossary, send != null, options, profileMap, options.MaxCharacters, group.Key);
            minTotalChars += minRequest.Request.InputCharacters;
        }
        if (requiredCalls > options.MaxRequests || minTotalChars > options.MaxCharacters)
            throw new InvalidOperationException("تجاوزت المعاينة حد الطلبات أو الأحرف المحدد.");
        foreach (var group in groups)
        {
            var translation = BuildBatchRequest(WorldMemory.Load(store, plan.Scope), plan, batch, new Work(), group.ToArray(), 1, translate: true,
                "", promptSuffix, session, null, glossary, send != null, options, profileMap, options.MaxCharacters - characters, group.Key);
            CheckPreviewBudget(options, translation.Request, requests, characters);
            characters += translation.Request.InputCharacters;
            var response = await SendPreviewRequestAsync(plan, translation.Route, translation.Request, send, 0.2, cancellation);
            tokens += response.Tokens;
            requests++;
            var translated = ApiProvider.ReadTranslationsAndTermsPartial(response.Content, translation.WireToReal.Keys,
                out _, out var newTerms);
            foreach (var row in translation.Rows)
            {
                if (translated.TryGetValue(translation.RealToWire[row.Id], out string? target))
                    drafts[row.Id] = Tokens.Restore(target, translation.Masked[row.Id].Map);
            }
            glossary.TryAddBotTerms(newTerms, overwrite: false);
        }

        var work = FinishTranslation(plan, batch, new Work(Drafts: drafts), glossary, settings.FastMode, settings.SmartReview);
        var reviewRows = settings.FastMode ? [] : textRows.Where(row => drafts.ContainsKey(row.Id)
            && work.Reviews?.ContainsKey(row.Id) != true).ToArray();
        var verdicts = new Dictionary<string, Review>();
        if (reviewRows.Length > 0)
        {
            var review = BuildBatchRequest(WorldMemory.Load(store, plan.Scope), plan, batch, work, reviewRows, 1, translate: false,
                "", promptSuffix, session, null, glossary, send != null, options, profileMap, options.MaxCharacters - characters);
            CheckPreviewBudget(options, review.Request, requests, characters);
            var response = await SendPreviewRequestAsync(plan, review.Route, review.Request, send, 0.1, cancellation);
            tokens += response.Tokens;
            requests++;
            var reviewed = ReadMapPartial<Review>(response.Content, review.WireToReal.Keys, out _);
            var knownSecrets = CollectSecrets(options, profileMap);
            foreach (var row in reviewRows)
            {
                var verdict = reviewed.GetValueOrDefault(review.RealToWire[row.Id])
                    ?? new Review(false, "لم يُعد المراجع قراراً لهذا السطر.");
                string suggestion = Tokens.Restore(verdict.Suggestion, review.Masked[row.Id].Map).Trim();
                if (!verdict.Ok && suggestion.Length > 0 && LocalIssue(plan, row, suggestion).Length == 0)
                {
                    drafts[row.Id] = suggestion;
                    verdict = new Review(true);
                }
                verdicts[row.Id] = verdict with { Reason = ProviderErrorSanitizer.SanitizeText(verdict.Reason, knownSecrets) };
            }
        }

        cancellation.ThrowIfCancellationRequested();
        var items = rows.Select(row =>
        {
            bool translated = drafts.TryGetValue(row.Id, out string? draft);
            draft ??= "";
            string issue = translated ? LocalIssue(plan, row, draft) : "لم يُعد النموذج ترجمة لهذا السطر.";
            if (issue.Length == 0 && verdicts.TryGetValue(row.Id, out var verdict) && !verdict.Ok)
                issue = string.IsNullOrWhiteSpace(verdict.Reason) ? "تحتاج المسودة إلى مراجعة المعنى." : verdict.Reason;
            return new SamplePreviewItem(row.Id, sections[row.Id], row.Source, draft, issue.Length == 0, issue, Saved: false);
        }).ToArray();
        if (saveDrafts && items.Any(item => item.QaPassed))
            SavePreviewDrafts(plan, rows, items, approveSaved, cancellation);

        return new(items, tokens, requests);
    }

    public HashSet<string> ReadFlaggedNoteUnitIds(TeamPlan? plan = null)
    {
        string? id = (plan ?? Latest)?.Id;
        if (id == null) return new(StringComparer.Ordinal);
        return store.Query("SELECT DISTINCT unit_id FROM team_notes WHERE run_id=$id AND unit_id<>''",
            row => row.GetString(0), ("$id", id)).ToHashSet(StringComparer.Ordinal);
    }

    public int ApplyValidNoteSuggestions(TeamPlan? plan = null, bool approve = false)
    {
        var targetPlan = plan ?? Latest;
        if (targetPlan == null) return 0;

        using var requestLock = new TranslationRunner(store).LockRequests();
        var updated = new HashSet<string>(StringComparer.Ordinal);
        store.Execute("BEGIN IMMEDIATE");
        try
        {
            RequireScope(store, targetPlan);
            targetPlan = targetPlan with { Glossary = store.Glossary() };
            var notes = store.Query("""
                SELECT unit_id, source, draft, suggestion FROM team_notes
                WHERE run_id=$id AND unit_id<>'' AND suggestion<>'' ORDER BY id DESC
                """, row => (Id: row.GetString(0), Source: row.GetString(1), Draft: row.GetString(2), Suggestion: row.GetString(3)),
                ("$id", targetPlan.Id));
            foreach (var note in notes)
            {
                if (updated.Contains(note.Id) || store.UnitsById(note.Id) is not { } current || current.Source != note.Source)
                    continue;
                if (current.Status is "approved" or "conflict")
                    continue;
                if (!string.IsNullOrEmpty(note.Draft) && current.Status != "pending"
                    && !string.Equals(current.Target, note.Draft, StringComparison.Ordinal))
                    continue;

                string suggestion = note.Suggestion.Trim();
                var row = new TeamRow(current.Id, current.Revision, current.Source, current.Context)
                {
                    Path = current.Path,
                    Locator = current.Locator
                };
                if (LocalIssue(targetPlan, row, suggestion).Length > 0) continue;

                current.Target = suggestion;
                store.Save(current, approve, pendingOnly: false);
                store.Execute("DELETE FROM team_notes WHERE run_id=$id AND unit_id=$uid",
                    ("$id", targetPlan.Id), ("$uid", note.Id));
                updated.Add(note.Id);
            }
            store.Execute("COMMIT");
        }
        catch { store.Execute("ROLLBACK"); throw; }
        return updated.Count;
    }

    public int CarryForwardNotes(TeamPlan? plan, IReadOnlyList<TeamNote> notes)
    {
        var targetPlan = plan ?? Latest;
        if (targetPlan == null || notes == null || notes.Count == 0) return 0;

        using var requestLock = new TranslationRunner(store).LockRequests();
        int inserted = 0;
        store.Execute("BEGIN IMMEDIATE");
        try
        {
            RequireScope(store, targetPlan);
            var existingIds = store.Query(
                "SELECT DISTINCT unit_id FROM team_notes WHERE run_id=$id AND unit_id<>''",
                row => row.GetString(0), ("$id", targetPlan.Id)).ToHashSet(StringComparer.Ordinal);
            foreach (var note in notes)
            {
                if (string.IsNullOrWhiteSpace(note.Id) || !existingIds.Add(note.Id))
                    continue;
                store.Execute("""
                    INSERT INTO team_notes(run_id,batch_id,unit_id,source,draft,suggestion,issue)
                    VALUES($run,0,$uid,$src,$draft,$sug,$issue)
                    """, ("$run", targetPlan.Id), ("$uid", note.Id), ("$src", note.Source),
                    ("$draft", note.Draft), ("$sug", note.Suggestion), ("$issue", note.Issue));
                inserted++;
            }
            store.Execute("COMMIT");
        }
        catch { store.Execute("ROLLBACK"); throw; }
        return inserted;
    }

    private TeamPlan CreatePreviewPlan(ProviderOptions options, TeamSettings settings) => new(
        Guid.NewGuid().ToString("N"), store.Get("source_scope"), store.Get("scanned_package"), store.Get("scanned_engine"),
        TranslationRunner.Connection(options), settings,
        new[] { "supervisor", "translator", "reviewer" }.ToDictionary(role => role, role => MakeInstructions(role, settings)),
        store.Glossary(), [], Workers: 1);

    private static bool IsNonTrivialSample(Unit unit, string engine)
    {
        string visible = UiLengthGuard.CleanVisibleText(unit.Source, engine).Trim();
        return (visible.Length >= 16 || visible.Any(char.IsWhiteSpace))
            && TextQualityClassifier.ClassifyString(visible) == StringQuality.Human;
    }

    private static TeamRow PreviewRow(Unit unit, string engine)
    {
        var length = UiLengthGuard.Evaluate(unit.Source, unit.Target, unit.Context, unit.Locator, engine);
        return new(unit.Id, unit.Revision, unit.Source, unit.Context,
            MaxTargetChars: length.Severity != UiLengthSeverity.NotApplicable ? Math.Max(0, length.RecommendedMaxLength) : 0)
            { Path = unit.Path, Locator = unit.Locator };
    }

    private static void CheckPreviewBudget(ProviderOptions options, TeamRequest request, int requests, int characters)
    {
        if (requests >= options.MaxRequests || request.InputCharacters > options.MaxCharacters - characters)
            throw new InvalidOperationException("تجاوزت المعاينة حد الطلبات أو الأحرف المحدد.");
    }

    private async Task<StructuredResponse> SendPreviewRequestAsync(TeamPlan plan, ResolvedRoute route, TeamRequest request,
        Func<TeamRequest, CancellationToken, Task<StructuredResponse>>? send, double temperature, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        RequireScope(store, plan);
        var response = send != null ? await send(request, cancellation)
            : await new ApiProvider(route.Options with { Model = route.Model }, plan.Engine)
                .RequestChatWithUsage(request.Instructions, request.History, request.Data, cancellation, temperature);
        store.RecordUsage(route.Options.Provider, route.Model, response.Tokens, request.InputCharacters);
        return response;
    }

    private void SavePreviewDrafts(TeamPlan plan, TeamRow[] rows, SamplePreviewItem[] items, bool approve,
        CancellationToken cancellation)
    {
        store.Execute("BEGIN IMMEDIATE");
        try
        {
            RequireScope(store, plan);
            var currentPlan = plan with { Glossary = store.Glossary() };
            for (int i = 0; i < items.Length; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                var item = items[i];
                if (!item.QaPassed) continue;
                var row = rows[i];
                var current = store.UnitsById(item.UnitId);
                if (current == null || !Unchanged(current, row, reviewDrafts: false) || current.Context != row.Context)
                    continue;
                string issue = LocalIssue(currentPlan, row, item.Target);
                if (issue.Length > 0)
                {
                    items[i] = item with { QaPassed = false, QaNote = issue };
                    continue;
                }

                current.Target = item.Target;
                store.Save(current, approve, pendingOnly: true);
                items[i] = item with { Saved = true };
            }
            store.Execute("COMMIT");
        }
        catch { store.Execute("ROLLBACK"); throw; }
    }
}
