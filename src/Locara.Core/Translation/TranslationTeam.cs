using System.Collections.Concurrent;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Locara.Core;

public sealed record AgentTarget(string Profile = "", string Model = "");
public sealed record TeamSettings(string Style = "", string Supervisor = "", string Translator = "", string Reviewer = "",
    string SupervisorModel = "", string TranslatorModel = "", string ReviewerModel = "", int Workers = 0,
    int BatchSize = 0, bool FastMode = false, bool ReviewDrafts = false,
    string SupervisorProfile = "", string TranslatorProfile = "", string ReviewerProfile = "",
    Dictionary<int, AgentTarget>? WorkerTargets = null, bool SmartReview = false, bool IncludeApproved = false, bool ShortenLength = false)
{
    // Model IDs only. The worker's resolved translation profile still owns the endpoint and credentials.
    public string UiModel { get; init; } = "";
    public string DialogueModel { get; init; } = "";
    public string RecoveryModel { get; init; } = "";
}
public sealed record TeamRow(string Id, long Revision, string Source, string Context, string ExistingTarget = "", int MaxTargetChars = 0)
{
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal long? DraftRevision { get; init; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal TeamRecovery? Recovery { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string Path { get; init; } = "";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string Locator { get; init; } = "";
}
public sealed record TeamBatch(int Id, string Section, TeamRow[] Rows);
public sealed record TeamPlan(string Id, string Scope, string Package, string Engine, string Connection, TeamSettings Settings,
    Dictionary<string, string> Prompts, Dictionary<string, string> Glossary, TeamBatch[] Batches, int Workers)
{
    private static readonly ConditionalWeakTable<Dictionary<string, string>, CompiledGlossary> Compiled = new();
    internal CompiledGlossary CompiledManualGlossary => Compiled.GetValue(Glossary, static terms => GlossaryConsistencyChecker.Compile(terms));
    [JsonIgnore]
    public bool HasInterruptedRecovery => Batches.Any(batch => batch.Rows.FirstOrDefault()?.Recovery?.MissingOnly == true);
    public bool UseSupervisor => TeamBatchPlanner.UseSupervisor(Settings.FastMode, Settings.ReviewDrafts,
        Workers, Batches.Select(batch => batch.Section).Distinct(StringComparer.Ordinal).Skip(1).Any(),
        Batches.Sum(batch => batch.Rows.Length));
}
public sealed record TeamRequest(string Role, string Model, string Instructions, string Data,
    int WorkerId = 0, string Profile = "", IReadOnlyList<ChatTurn>? History = null)
{
    public int InputCharacters => Instructions.Length + Data.Length + (History?.Sum(t => t.Content.Length) ?? 0);
}
public sealed record TeamNote(string Id, string Source, string Draft, string Suggestion, string Issue);
public sealed record AgentActivity(int WorkerId, string Role, string Stage, string Section,
    int BatchId, int RowCount, string Detail, TokenUsage? DeltaTokens = null,
    string Model = "", string Profile = "", string? SampleSource = null, string? SampleTarget = null)
{
    public bool? LocalRoute { get; init; }
}
public sealed record TeamProgress(int Completed, int Total, int Unknown, int Saved, TranslationUsage Usage,
    string Section = "", string PauseReason = "", AgentActivity? Activity = null)
{
    public ContentCategoryCounts? Categories { get; init; }
    public TeamOutcome? Outcome { get; init; }
    public TeamCapacitySnapshot? Capacity { get; init; }
    public bool RetryingMissing { get; init; }
    public long SessionCachedTokens { get; init; }
}

public sealed record ArabicPromptPreset(
    string Id,
    string Name,
    string Description,
    string Style,
    string Supervisor,
    string Translator,
    string Reviewer);

public static class ArabicPromptPresets
{
    public static IReadOnlyList<ArabicPromptPreset> All { get; } =
    [
        new(
            "balanced",
            "متوازن قياسي (موصى به للألعاب المتنوعة)",
            "فصحى معاصرة سلسة؛ موجزة للأزرار والقوائم وطبيعية للحوارات والوصف.",
            "فصحى معاصرة طبيعية وسلسة؛ صياغة موجزة ومباشرة لعناصر الواجهة والأزرار، وحوارات حيوية خالية من الحرفية والركاكة.",
            "وحّد المصطلحات المتكررة بين الأقسام وميّز بوضوح بين أقسام الواجهات القصيرة وأقسام الحوارات والسرد.",
            "ترجم الأزرار والعناوين بإيجاز يناسب مساحة الواجهة، وانقل الحوارات بأسلوب عربي طبيعي مع الحفاظ التام على جميع المتغيرات والوسوم.",
            "تحقق من سلامة الرموز وسلاسة الصياغة العربية ومطابقة مصطلحات المعجم دون إطالة تفسد تخطيط الواجهة."),
        new(
            "story-rpg",
            "قصصي وسينمائي (RPG والمغامرات السردية)",
            "لغة أدبية معبّرة تحافظ على بصمة الشخصيات ونبرة المشاهد العاطفية.",
            "فصحى سردية غنية ومعبّرة تليق بالألعاب القصصية وتقمّص الأدوار؛ راعِ اختلاف نبرة كل شخصية ومكانتها وانفعالها في المشهد.",
            "استخرج أسماء الأماكن والفصائل والألقاب المتكررة وعمّم صيغتها العربية الموحّدة على المترجمين مع توضيح نبرة كل فصل.",
            "انقل روح الحوار والإيقاع الدرامي بالعربية الفصحى الطبيعية، وتجنّب التراكيب المترجمة حرفياً من الإنجليزية.",
            "دقّق في اتساق الضمائر والتذكير والتأنيث وألقاب الشخصيات وجودة السبك الأدبي وسلامة الوسوم."),
        new(
            "action-ui",
            "حركي ومقتضب للواجهات (أكشن / بقاء / بطاقات)",
            "عبارات قصيرة وحاسمة تناسب البطاقات الضيقة وشاشات القتال السريعة.",
            "فصحى رشيقة شديدة الإيجاز والوضوح؛ أولوية قصوى لقِصر العبارات في البطاقات والتنبيهات وتأثيرات المهارات.",
            "وجّه الفريق لتوحيد أفعال التأثيرات القتالية (مثل: يلحق ضرراً، يمنح درعاً، يقلل المهلة) بصيغة ثابتة ومختصرة.",
            "اكتب أوصاف البطاقات والمهارات بأقصر صياغة عربية دقيقة ومفهومة فوراً أثناء اللعب السريع مع صون الأرقام والإشارات.",
            "ارفض أي ترجمة مطوّلة تفيض خارج الأزرار أو البطاقات واقترح بديلاً مكافئاً أكثر إيجازاً ودقة."),
        new(
            "scifi-sim",
            "خيال علمي وتقني (Sci-Fi / محاكاة وإدارة)",
            "مصطلحات علمية وهندسية دقيقة ومتسقة لأنظمة المركبات والمستعمرات.",
            "فصحى علمية وتقنية حديثة وواضحة؛ دقة عالية في تعريب المصطلحات الهندسية والفيزيائية ووحدات القياس وسجلات الأنظمة.",
            "اضبط مسرداً موحّداً للموارد والعناصر الكيميائية والوحدات الهندسية وأنظمة التحكم عبر كافة ملفات اللعبة.",
            "استخدم مصطلحات علمية عربية معتمدة ومفهومة، وحافظ على دقة النسب المئوية والوحدات والرموز البرمجية.",
            "تحقق من الدقة العلمية وعدم الخلط بين المصطلحات التقنية المتقاربة وسلامة وسوم التنسيق والروابط."),
        new(
            "fantasy-lore",
            "فانتازيا ملحمية وتاريخية (عصور وسطى وأساطير)",
            "عربية رصينة فخمة تلائم الممالك والمخطوطات والقدرات السحرية.",
            "فصحى تراثية رصينة وفخمة دون غرابة معجمية؛ تمنح العالم الأسطوري والمخطوطات والمهارات هيبتها الأصيلة.",
            "وحّد أسماء الرتب القتالية والمدارس السحرية والمخلوقات الأسطورية والأسلحة بنسق عربي أصيل ومتسق.",
            "صُغ الأوصاف والأساطير والمراسيم بلغة عربية جزلة واضحة المعنى، واجعل أسماء العناصر والمهارات مميزة وجذابة.",
            "راجع فخامة الأسلوب وسلامة الإعراب والتراكيب وخلوّ النص من المفردات العصرية الدخيلة على عالم الفانتازيا."),
        new(
            "indie-light",
            "خفيف وكوميدي (Indie / منصات وألعاب مرحة)",
            "عربية عفوية خفيفة الظل تنقل الدعابات والتورية بروح عربية طبيعية.",
            "فصحى خفيفة وعفوية قريبة من اللاعب؛ انقل الطرافة والتلاعب اللفظي ببدائل عربية ذكية ومبهجة بدلاً من الترجمة الحرفية الجافة.",
            "نبّه المترجمين إلى المواضع الفكاهية والإشارات الساخرة لضمان نقل روح الدعابة باتساق في جميع الحوارات.",
            "ابتكر صياغات عربية مرِحة وطبيعية تحافظ على خفة ظل النص الأصلي ومعناه دون الإخلال بالرموز أو طول السطر.",
            "تأكد من أن النكات والتعليقات المرحة تبدو طبيعية ومضحكة بالعربية وليست ترجمة حرفية غامضة.")
    ];

    public static ArabicPromptPreset? Find(string? id) =>
        string.IsNullOrWhiteSpace(id)
            ? null
            : All.FirstOrDefault(p => p.Id.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase));

    public static TeamSettings ApplyTo(TeamSettings current, string presetId)
    {
        var preset = Find(presetId) ?? throw new ArgumentException($"قالب التوجيهات غير معروف: {presetId}", nameof(presetId));
        return current with
        {
            Style = preset.Style,
            Supervisor = preset.Supervisor,
            Translator = preset.Translator,
            Reviewer = preset.Reviewer
        };
    }
}

internal sealed class RouteCooldownGate
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> deadlines = new(StringComparer.Ordinal);

    public void RecordCooldown(string routeKey, TimeSpan delay)
    {
        var deadline = DateTimeOffset.UtcNow + delay;
        deadlines.AddOrUpdate(routeKey, deadline, (_, current) => current > deadline ? current : deadline);
    }

    public async Task WaitIfNeededAsync(string routeKey, CancellationToken cancellation)
    {
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!deadlines.TryGetValue(routeKey, out var deadline)) return;
            var remaining = deadline - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero) return;
            await Task.Delay(remaining, cancellation);
        }
    }
}

public sealed partial class TranslationTeam(ProjectStore store)
{
    // One run only. Never persist consent or expand the set of configured worker profiles.
    public bool AllowWorkerFailover { get; init; }

    public const string ScoutFallbackStage = "توزيع بديل";
    private const int MaxWorkers = 16;
    private static readonly object LogLock = new();

    public string LogPath => Path.Combine(store.DirectoryPath, "team-live.log");

    private static void WriteLog(string logPath, string message)
    {
        try
        {
            string safeLine = ProviderErrorSanitizer.SanitizeText(message, maxLength: 600);
            string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {safeLine}{Environment.NewLine}";
            lock (LogLock) File.AppendAllText(logPath, line, System.Text.Encoding.UTF8);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string[] CollectSecrets(ProviderOptions primary, IReadOnlyDictionary<string, ProviderOptions>? profiles)
    {
        var secrets = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(primary.ApiKey)) secrets.Add(primary.ApiKey);
        if (profiles != null)
        {
            foreach (var profile in profiles.Values)
            {
                if (!string.IsNullOrEmpty(profile.ApiKey))
                    secrets.Add(profile.ApiKey);
            }
        }
        return secrets.Count == 0 ? [] : [.. secrets];
    }

    private sealed class RunTelemetry
    {
        public int Completed;
        public int Saved;
        public int Requests;
        public int Characters;
        public long InputTokens;
        public long OutputTokens;
        public long TotalTokens;
        public long CachedTokens;
        public volatile bool BudgetStopped;

        private TeamOutcome? outcome;
        private readonly Dictionary<int, TeamOutcome> batches;
        private readonly TeamCapacity? capacity;
        private readonly bool retryMissing;

        public RunTelemetry(TeamProgress initial, Dictionary<int, TeamOutcome>? batches = null,
            TeamCapacity? capacity = null, bool retryMissing = false)
        {
            outcome = initial.Outcome;
            this.batches = batches ?? [];
            this.capacity = capacity;
            this.retryMissing = retryMissing;
            Completed = initial.Completed;
            Saved = initial.Saved;
            Requests = initial.Usage.Requests;
            Characters = initial.Usage.Characters;
            InputTokens = initial.Usage.InputTokens;
            OutputTokens = initial.Usage.OutputTokens;
            TotalTokens = initial.Usage.TotalTokens;
        }

        public void RefreshBatch(ProjectStore worker, TeamPlan plan, int batchId)
        {
            if (outcome == null) return;
            var scope = ReadScopes(worker, plan.Id, batchId - 1, 1).Single();
            var current = worker.UnitsByExactIds(scope.Rows.Select(r => r.Id).ToArray()).ToDictionary(u => u.Id);
            var flags = worker.Query("""
                SELECT n.unit_id FROM team_notes n JOIN units u ON u.id=n.unit_id AND u.source=n.source
                WHERE n.run_id=$id AND n.batch_id=$batch AND u.active=1
                """, r => r.GetString(0), ("$id", plan.Id), ("$batch", batchId)).ToHashSet(StringComparer.Ordinal);
            var item = Measure(scope, current, flags, true, !plan.Settings.ReviewDrafts);
            lock (batches)
            {
                if (batches.TryGetValue(batchId, out var previous))
                    Volatile.Write(ref outcome, outcome.Add(previous, -1).Add(item));
                batches[batchId] = item;
            }
        }

        public TeamProgress Snapshot(int total, string section, AgentActivity? activity = null) =>
            new(Volatile.Read(ref Completed), total, 0, Volatile.Read(ref Saved),
                new TranslationUsage(Volatile.Read(ref Characters), Volatile.Read(ref Requests),
                    Volatile.Read(ref InputTokens), Volatile.Read(ref OutputTokens), Volatile.Read(ref TotalTokens)),
                Section: section, Activity: activity)
            {
                SessionCachedTokens = Volatile.Read(ref CachedTokens), Outcome = Volatile.Read(ref outcome),
                Capacity = capacity?.Snapshot, RetryingMissing = retryMissing
            };
    }

    public static string PromptPreview(string role, TeamSettings settings) => MakeInstructions(role, settings);

    public TeamPlan Capture(IEnumerable<Unit> selection, ProviderOptions options, TeamSettings settings,
        IReadOnlyDictionary<string, ProviderOptions>? profiles = null)
    {
        RequireScan(store);
        var profileMap = NormalizeProfiles(profiles);
        ValidateSettings(options, settings, profileMap);
        var filtered = settings.ReviewDrafts
            ? selection.Where(row => (row.Status is "translated" or "imported" || (settings.IncludeApproved && row.Status == "approved"))
                && !string.IsNullOrWhiteSpace(row.Target))
            : selection.Where(row => row.Status == "pending");
        string engine = store.Get("scanned_engine");
        TeamRow Prepare(Unit row)
        {
            var lenEval = UiLengthGuard.Evaluate(row.Source, row.Target, row.Context, row.Locator, engine);
            return new TeamRow(row.Id, row.Revision, row.Source, row.Context,
                settings.ReviewDrafts ? row.Target : "",
                MaxTargetChars: lenEval.Severity != UiLengthSeverity.NotApplicable && lenEval.RecommendedMaxLength > 0
                    ? lenEval.RecommendedMaxLength : 0) { Path = row.Path, Locator = row.Locator };
        }
        var batches = TeamBatchPlanner.Partition(filtered.DistinctBy(row => row.Id), options, settings)
            .Select((chunk, index) => new TeamBatch(index + 1, chunk.Section, chunk.Rows.Select(Prepare).ToArray()))
            .ToArray();
        if (batches.Length == 0)
            throw new InvalidOperationException(settings.ReviewDrafts
                ? "لا توجد مسودات للمراجعة في النطاق المحدد."
                : "لا توجد نصوص معلّقة في نطاق الفريق.");
        int workers = TeamBatchPlanner.ResolveWorkers(settings.Workers, options.MaxRequests,
            batches.Any(batch => batch.Section != batches[0].Section), batches.Length);
        var prompts = new[] { "supervisor", "translator", "reviewer" }.ToDictionary(role => role, role => MakeInstructions(role, settings));
        return new(Guid.NewGuid().ToString("N"), store.Get("source_scope"), store.Get("scanned_package"), store.Get("scanned_engine"),
            TranslationRunner.Connection(options), settings, prompts, store.Glossary(), batches, workers);
    }

    internal static string SectionName(Unit row)
    {
        if (StarTruckerCatalog.IsMenuContext(row.Context)) return StarTruckerCatalog.MenuContext;
        var segments = row.Locator.Split('/', 3);
        return segments.Length == 3 && segments[0].Length == 0 ? row.Path + " · " + segments[1] : row.Path;
    }

    private sealed record ResolvedRoute(string ProfileName, ProviderOptions Options, string Model)
    {
        public string CooldownKey =>
            $"{Options.Provider.ToLowerInvariant()}\n{ApiProvider.ResolveEndpoint(Options with { Model = Model }).AbsoluteUri}\n{Model}";
    }

    private static Dictionary<string, ProviderOptions>? NormalizeProfiles(IReadOnlyDictionary<string, ProviderOptions>? profiles)
    {
        if (profiles == null || profiles.Count == 0) return null;
        var map = new Dictionary<string, ProviderOptions>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in profiles)
        {
            string key = entry.Key.Trim();
            if (key.Length > 0) map[key] = entry.Value;
        }
        return map.Count > 0 ? map : null;
    }

    public static (string Profile, string Model) ResolveAssignment(TeamSettings settings, ProviderOptions primary,
        IReadOnlyDictionary<string, ProviderOptions>? profiles, int workerId, string role)
    {
        var route = ResolveRoute(settings, primary, NormalizeProfiles(profiles), workerId, role, strict: false);
        return (route.ProfileName, route.Model);
    }

    internal static (string Provider, string Model, ProviderOptions Options) ResolveRoleRoute(
        TeamSettings settings,
        ProviderOptions primary,
        IReadOnlyDictionary<string, ProviderOptions>? profiles,
        string role,
        int workerId = 0)
    {
        var route = ResolveRoute(settings, primary, NormalizeProfiles(profiles), workerId, role, strict: false);
        return (route.Options.Provider, route.Model, route.Options);
    }

    private static ResolvedRoute ResolveRoute(TeamSettings settings, ProviderOptions primary,
        IReadOnlyDictionary<string, ProviderOptions>? profiles, int workerId, string role, bool strict = true)
    {
        string roleProfile = (role switch
        {
            "supervisor" => settings.SupervisorProfile,
            "reviewer" => settings.ReviewerProfile,
            _ => settings.TranslatorProfile
        } ?? "").Trim();
        string roleModel = (role switch
        {
            "supervisor" => settings.SupervisorModel,
            "reviewer" => settings.ReviewerModel,
            _ => settings.TranslatorModel
        } ?? "").Trim();

        string chosenProfile = roleProfile;
        string chosenModel = roleModel;
        bool workerChangedProfile = false;

        if (workerId > 0 && settings.WorkerTargets != null
            && settings.WorkerTargets.TryGetValue(workerId, out var workerTarget) && workerTarget != null)
        {
            string wProfile = (workerTarget.Profile ?? "").Trim();
            string wModel = (workerTarget.Model ?? "").Trim();
            if (wProfile.Length > 0)
            {
                chosenProfile = wProfile;
                workerChangedProfile = true;
                chosenModel = wModel;
            }
            else if (wModel.Length > 0)
            {
                chosenModel = wModel;
            }
        }

        ProviderOptions targetOptions = primary;
        if (chosenProfile.Length > 0)
        {
            if (profiles != null && profiles.TryGetValue(chosenProfile, out var found))
                targetOptions = found;
            else if (strict)
                throw new InvalidOperationException($"ملف الاتصال «{chosenProfile}» غير موجود أو محذوف. اختر اتصالاً محفوظاً أو الافتراضي.");
        }

        string effectiveModel = chosenModel.Length > 0
            ? chosenModel
            : (workerChangedProfile || chosenProfile.Length > 0) && !string.IsNullOrWhiteSpace(targetOptions.Model)
                ? targetOptions.Model
                : primary.Model;
        string? specialist = role switch
        {
            "ui" => settings.UiModel,
            "dialogue" => settings.DialogueModel,
            "recovery" => settings.RecoveryModel,
            _ => null
        };
        return new ResolvedRoute(chosenProfile, targetOptions,
            string.IsNullOrWhiteSpace(specialist) ? effectiveModel : specialist.Trim());
    }

    public static void ValidateRoleModels(TeamSettings settings, IEnumerable<string> knownSecrets)
    {
        foreach (var model in new[] { settings.SupervisorModel, settings.TranslatorModel, settings.ReviewerModel,
                     settings.UiModel, settings.DialogueModel, settings.RecoveryModel })
        {
            if (string.IsNullOrWhiteSpace(model)) continue;
            if (model.Any(char.IsControl) || model.Contains("://", StringComparison.Ordinal)
                || ProviderErrorSanitizer.SanitizeText(model, maxLength: 0) != model.Trim()
                || knownSecrets.Any(key => ProviderCredentialScope.ContainsKey(model, key)))
                throw new ArgumentException("أدخل اسم النموذج فقط دون عنوان خادم أو بيانات اعتماد.");
        }
    }

    // Pure preflight for clients that must validate before saving settings or filling drafts.
    public static void ValidateConfiguration(ProviderOptions options, TeamSettings settings,
        IReadOnlyDictionary<string, ProviderOptions>? profiles = null) =>
        ValidateSettings(options, settings, NormalizeProfiles(profiles));

    private static void ValidateSettings(ProviderOptions options, TeamSettings settings,
        IReadOnlyDictionary<string, ProviderOptions>? profiles = null)
    {
        if (options.Provider.Equals("azure", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("اختر مزوّداً يدعم تعليمات النظام لتشغيل الفريق.");
        if (settings.Workers is < 0 or > MaxWorkers || settings.BatchSize is < 0 or > 80
            || options.MaxCharacters <= 0 || options.MaxRequests <= 0 || options.BatchSize <= 0)
            throw new ArgumentException($"حدّد عدداً صالحاً للعاملين (1–{MaxWorkers}) وحجم دفعة وميزانية موجبة.");

        void ValidateRoute(ResolvedRoute route)
        {
            if (route.Options.Provider.Equals("azure", StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException($"ملف الاتصال «{(route.ProfileName.Length > 0 ? route.ProfileName : route.Options.Provider)}» يستخدم Azure الذي لا يدعم تعليمات النظام للفريق.");
            ApiProvider.ResolveEndpoint(route.Options with { Model = route.Model });
        }

        ValidateRoleModels(settings, CollectSecrets(options, profiles));
        ApiProvider.ResolveEndpoint(options);
        ValidateRoute(ResolveRoute(settings, options, profiles, 0, "supervisor"));
        void ValidateWorker(int workerId)
        {
            ValidateRoute(ResolveRoute(settings, options, profiles, workerId, "translator"));
            ValidateRoute(ResolveRoute(settings, options, profiles, workerId, "reviewer"));
            if (!string.IsNullOrWhiteSpace(settings.UiModel)) ValidateRoute(ResolveRoute(settings, options, profiles, workerId, "ui"));
            if (!string.IsNullOrWhiteSpace(settings.DialogueModel)) ValidateRoute(ResolveRoute(settings, options, profiles, workerId, "dialogue"));
            if (!string.IsNullOrWhiteSpace(settings.RecoveryModel)) ValidateRoute(ResolveRoute(settings, options, profiles, workerId, "recovery"));
        }
        ValidateWorker(0);

        if (settings.WorkerTargets != null)
        {
            foreach (var entry in settings.WorkerTargets)
            {
                if (entry.Key is < 1 or > MaxWorkers || entry.Value == null) continue;
                if (string.IsNullOrWhiteSpace(entry.Value.Profile) && string.IsNullOrWhiteSpace(entry.Value.Model)) continue;
                ValidateWorker(entry.Key);
            }
        }
    }

    public string WorldBrief(TeamPlan plan) => ReadSupervisor(store, plan.Id).WorldBrief is { Length: > 0 } brief
        ? brief : new ProjectSettings(store).WorldBrief;

    // Keep the original CLR signature for clients compiled before graceful pause was added.
    public Task<TeamProgress> Run(TeamPlan plan, ProviderOptions options, IProgress<TeamProgress>? progress,
        CancellationToken cancellation, Func<TeamRequest, CancellationToken, Task<string>>? send,
        bool approveReviewed, int? overrideWorkers, bool? overrideFastMode,
        IReadOnlyDictionary<string, ProviderOptions>? profiles, TeamSettings? overrideSettings) =>
        Run(plan, options, progress, cancellation, send, approveReviewed, overrideWorkers, overrideFastMode,
            profiles, overrideSettings, default);

    // Preserve the graceful-pause CLR entry point as well.
    public Task<TeamProgress> Run(TeamPlan plan, ProviderOptions options, IProgress<TeamProgress>? progress,
        CancellationToken cancellation, Func<TeamRequest, CancellationToken, Task<string>>? send,
        bool approveReviewed, int? overrideWorkers, bool? overrideFastMode,
        IReadOnlyDictionary<string, ProviderOptions>? profiles, TeamSettings? overrideSettings,
        CancellationToken drainAfterCurrentBatch) =>
        Run(plan, options, progress, cancellation, send, approveReviewed, overrideWorkers, overrideFastMode,
            profiles, overrideSettings, drainAfterCurrentBatch, retryMissing: false);

    public async Task<TeamProgress> Run(TeamPlan plan, ProviderOptions options, IProgress<TeamProgress>? progress,
        CancellationToken cancellation = default, Func<TeamRequest, CancellationToken, Task<string>>? send = null,
        bool approveReviewed = false, int? overrideWorkers = null, bool? overrideFastMode = null,
        IReadOnlyDictionary<string, ProviderOptions>? profiles = null, TeamSettings? overrideSettings = null,
        CancellationToken drainAfterCurrentBatch = default, bool retryMissing = false)
    {
        using var requestLock = new TranslationRunner(store).LockRequests();
        var profileMap = NormalizeProfiles(profiles);
        var effectiveSettings = overrideSettings == null
            ? plan.Settings
            : plan.Settings with
            {
                SupervisorProfile = (overrideSettings.SupervisorProfile ?? "").Trim(),
                TranslatorProfile = (overrideSettings.TranslatorProfile ?? "").Trim(),
                ReviewerProfile = (overrideSettings.ReviewerProfile ?? "").Trim(),
                SupervisorModel = (overrideSettings.SupervisorModel ?? "").Trim(),
                TranslatorModel = (overrideSettings.TranslatorModel ?? "").Trim(),
                ReviewerModel = (overrideSettings.ReviewerModel ?? "").Trim(),
                UiModel = (overrideSettings.UiModel ?? "").Trim(),
                DialogueModel = (overrideSettings.DialogueModel ?? "").Trim(),
                RecoveryModel = (overrideSettings.RecoveryModel ?? "").Trim(),
                WorkerTargets = overrideSettings.WorkerTargets,
                Workers = overrideSettings.Workers > 0 ? overrideSettings.Workers : plan.Settings.Workers,
                FastMode = !plan.Settings.ReviewDrafts && overrideSettings.FastMode,
                SmartReview = !plan.Settings.ReviewDrafts && !overrideSettings.FastMode && overrideSettings.SmartReview
            };
        ValidateSettings(options, effectiveSettings, profileMap);
        RequireScope(store, plan);
        string activeConnection = TranslationRunner.Connection(options);
        if (overrideSettings == null && profileMap == null && plan.Connection != activeConnection)
            throw new InvalidOperationException("استخدم اتصال المزوّد والنموذج المحفوظَين مع تشغيل الفريق.");
        cancellation.ThrowIfCancellationRequested();
        new TranslationRunner(store).RecoverAttempts();
        var retryBatchIds = retryMissing ? new HashSet<int>() : null;
        plan = PrepareRun(plan, cancellation, overrideSettings != null ? effectiveSettings : null,
            overrideSettings != null || profileMap != null ? activeConnection : null, retryBatchIds);
        if (ReadSummary(store, plan).Unknown > 0 || retryBatchIds is { Count: 0 }) return Summary(plan);
        if (retryBatchIds == null)
        {
            // Resume an interrupted selective retry before offering the remaining plan.
            var interrupted = plan.Batches.Where(b => b.Rows.FirstOrDefault()?.Recovery?.MissingOnly == true)
                .Select(b => b.Id).ToHashSet();
            if (interrupted.Count > 0) retryBatchIds = interrupted;
        }
        bool selective = retryBatchIds != null;
        if (selective) approveReviewed = false;
        if (approveReviewed) ApproveReady(plan);

        bool fastMode = !plan.Settings.ReviewDrafts && (overrideFastMode ?? plan.Settings.FastMode);
        bool smartReview = !fastMode && !plan.Settings.ReviewDrafts && plan.Settings.SmartReview;
        int concurrency = Math.Clamp(overrideWorkers ?? plan.Workers, 1, Math.Max(1, Math.Min(MaxWorkers, plan.Batches.Length)));

        Func<TeamRequest, CancellationToken, Task<StructuredResponse>> sendStructured = send != null
            ? async (request, token) => new StructuredResponse(await send(request, token), new TokenUsage())
            : (request, token) =>
            {
                var route = ResolveRoute(plan.Settings, options, profileMap, request.WorkerId, request.Role);
                return new ApiProvider(route.Options with { Model = request.Model }, plan.Engine)
                    .RequestChatWithUsage(request.Instructions, request.History, request.Data, token,
                        temperature: request.Role == "reviewer" ? 0.1 : 0.2);
            };

        var cooldowns = new RouteCooldownGate();
        var capacity = new TeamCapacity(concurrency);
        var batchOutcomes = new Dictionary<int, TeamOutcome>();
        var telemetry = new RunTelemetry(Reconcile(plan, batchOutcomes), batchOutcomes, capacity, selective);
        progress?.Report(telemetry.Snapshot(plan.Batches.Length, ""));
        string logPath = LogPath;
        string[] knownSecrets = CollectSecrets(options, profileMap);
        var supRoute = ResolveRoute(plan.Settings, options, profileMap, 0, "supervisor");
        var trRoute = ResolveRoute(plan.Settings, options, profileMap, 0, "translator");
        var rvRoute = ResolveRoute(plan.Settings, options, profileMap, 0, "reviewer");
        int customWorkers = plan.Settings.WorkerTargets?.Count(kv => kv.Key >= 1 && kv.Key <= concurrency
            && kv.Value != null && (!string.IsNullOrWhiteSpace(kv.Value.Profile) || !string.IsNullOrWhiteSpace(kv.Value.Model))) ?? 0;
        string modeLabel = plan.Settings.ShortenLength ? "shorten-ui" : plan.Settings.ReviewDrafts ? "review-drafts" : fastMode ? "fast" : smartReview ? "smart-bots" : "team";
        WriteLog(logPath, $"=== START run={plan.Id} mode={modeLabel} workers={concurrency} batches={plan.Batches.Length} primary={options.Model} translator={FormatRoute(trRoute)} reviewer={FormatRoute(rvRoute)} customWorkers={customWorkers} ===");

        var terms = store.BotGlossaryEntries();
        var lore = terms.Where(t => t.Note == "lore-bot").ToDictionary(t => t.Source, t => t.Target, StringComparer.OrdinalIgnoreCase);
        var liveGlossary = new LiveGlossary(plan.Glossary, lore);
        liveGlossary.TryAddBotTerms(terms.Where(t => t.Note != "lore-bot").ToDictionary(t => t.Source, t => t.Target), overwrite: false);
        var liveTm = new LiveTranslationMemory();
        liveTm.SeedFromStore(store, plan.Engine);
        var project = new ProjectSettings(store);
        var existingSupervisor = ReadSupervisor(store, plan.Id);
        string worldBrief = existingSupervisor.WorldBrief is { Length: > 0 } brief ? brief : project.WorldBrief;
        var workers = Enumerable.Range(1, concurrency).ToArray();
        ResolvedRoute WorkerRoute(int id, string role) => ResolveRoute(plan.Settings, options, profileMap, id, role);

        Dictionary<string, Assignment> assignments = existingSupervisor.Sections ?? new(StringComparer.Ordinal);
        if (!selective && !fastMode && plan.UseSupervisor && !drainAfterCurrentBatch.IsCancellationRequested)
        {
            progress?.Report(telemetry.Snapshot(plan.Batches.Length, "بوت الكشّاف",
                new AgentActivity(0, "بوت الكشّاف", "تحليل العالم", "", 0, plan.Batches.Length, "يستخرج مسرد الشخصيات والمصطلحات ويبني هوية اللعبة…",
                    Model: supRoute.Model, Profile: supRoute.ProfileName)));
            SupervisorState? plannedState;
            for (int retry = 0; ; retry++)
            {
                try { plannedState = await PlanSections(plan, options, sendStructured, supRoute, cooldowns, telemetry, liveGlossary, knownSecrets, cancellation); break; }
                catch (Exception error) when (!cancellation.IsCancellationRequested && retry < ProviderRetry.MaxRetries(error)
                    && !ReadSupervisor(store, plan.Id).InFlight)
                {
                    var delay = RetryDelay(error, TimeSpan.FromSeconds(retry + 1), cooldowns, supRoute.CooldownKey);
                    await Task.Delay(delay, cancellation);
                }
                catch (Exception error) when (!cancellation.IsCancellationRequested &&
                    !ReadSupervisor(store, plan.Id).InFlight && (ProviderRetry.MaxRetries(error) > 0 ||
                    ProviderRetry.Kind(error) is ProviderErrorKind.CapacityExhausted or ProviderErrorKind.ContextLengthExceeded ||
                    (error is HttpRequestException
                        { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } &&
                        workers.All(id => !SameRoute(supRoute, WorkerRoute(id, "translator"))))))
                {
                    var fallbackSections = plan.Batches.Select(batch => batch.Section).Distinct()
                        .Select((section, index) => (section, worker: index % concurrency + 1))
                        .ToDictionary(item => item.section, item => new Assignment(item.worker, ""));
                    plannedState = new SupervisorState(Sections: fallbackSections, WorldBrief: worldBrief,
                        Error: "تعذّر تحليل الكشّاف. وُزّعت الأقسام تلقائياً دون تعليمات جديدة.");
                    WriteSupervisor(store, plan.Id, plannedState);
                    string fallbackDetail = error is ProviderHttpException { StatusCode: { } fallbackCode } httpErr
                        ? $"{error.GetType().Name} HTTP {(int)fallbackCode} ({httpErr.Kind})"
                        : error.GetType().Name;
                    WriteLog(logPath, $"Supervisor fallback: {fallbackDetail}");
                    break;
                }
            }
            if (plannedState?.Sections == null)
            {
                cancellation.ThrowIfCancellationRequested();
                return Summary(plan);
            }
            assignments = plannedState.Sections;
            if (plannedState.WorldBrief.Length > 0) worldBrief = plannedState.WorldBrief;
            foreach (var term in plannedState.AutoGlossary ?? []) lore[term.Key] = term.Value;
            int learnedCount = plannedState.AutoGlossary?.Count ?? 0;
            bool fallback = plannedState.Error.Length > 0;
            string scoutDone = fallback ? plannedState.Error : learnedCount > 0
                ? $"جهّز هوية اللعبة ووحد {learnedCount} مصطلحاً عبر {assignments.Count} أقسام"
                : $"جهّز تعليمات {assignments.Count} أقسام";
            progress?.Report(telemetry.Snapshot(plan.Batches.Length, "",
                new AgentActivity(0, "بوت الكشّاف", fallback ? ScoutFallbackStage : "انتهى", "", 0, assignments.Count, scoutDone,
                    Model: supRoute.Model, Profile: supRoute.ProfileName)));
        }

        // Keep the shared world brief stable. Select terms and reference notes per request.
        string promptSuffix = "\n" + ProjectSettings.DescribePlayerAddressRule(project.PlayerAddress)
            + "\nتجنّب الصياغات المترجمة حرفياً مثل «تم + المصدر» و«يقوم بـ + المصدر»، واكتب أزرار القوائم بصيغة المصدر مثل «حفظ / خروج»، والتزم بعلامات الترقيم العربية «، ؟ ؛».";
        if (worldBrief.Length > 0) promptSuffix += "\nبطاقة عالم اللعبة والشخصيات\n" + worldBrief;

        // Build contiguous scene lanes so each Translator Bot processes consecutive batches of a scene in order.
        var preferredWorkers = assignments.Count > 0
            ? assignments.ToDictionary(kv => kv.Key, kv => kv.Value.Worker, StringComparer.Ordinal)
            : null;
        var scheduled = retryBatchIds == null ? plan.Batches : plan.Batches.Where(b => retryBatchIds.Contains(b.Id)).ToArray();
        var allLanes = SceneLaneBuilder.BuildLanes(scheduled, concurrency, fastMode, preferredWorkers);
        var workerAssignedLanes = Enumerable.Range(1, concurrency)
            .ToDictionary(w => w, _ => new ConcurrentQueue<SceneLane>());
        foreach (var lane in allLanes)
        {
            int targetWorker = Math.Clamp(lane.PreferredWorker, 1, concurrency);
            workerAssignedLanes[targetWorker].Enqueue(lane);
        }

        bool TryDequeueNextLane(int workerId, out SceneLane? nextLane)
        {
            if (workerAssignedLanes[workerId].TryDequeue(out nextLane))
                return true;
            // Only steal an entire unstarted contiguous lane if this worker finished all its own lanes
            foreach (var kv in workerAssignedLanes)
            {
                if (kv.Key != workerId
                    && SameRoute(WorkerRoute(workerId, "translator"), WorkerRoute(kv.Key, "translator"))
                    && (fastMode || SameRoute(WorkerRoute(workerId, "reviewer"), WorkerRoute(kv.Key, "reviewer")))
                    && kv.Value.TryDequeue(out nextLane))
                    return true;
            }
            nextLane = null;
            return false;
        }

        var batchById = plan.Batches.ToDictionary(b => b.Id);
        var failedRoutes = new ConcurrentDictionary<(string CooldownKey, string ApiKey), Exception>();
        using var runCts = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        Exception? fatalError = null;
        var workerTasks = workers.Select(workerId => Task.Run(async () =>
        {
            using var worker = new ProjectStore(store.DirectoryPath);
            var defaultRoute = ResolveRoute(plan.Settings, options, profileMap, workerId,
                plan.Settings.ReviewDrafts ? "reviewer" : "translator");
            try
            {
                while (!telemetry.BudgetStopped && !drainAfterCurrentBatch.IsCancellationRequested &&
                    TryDequeueNextLane(workerId, out var lane) && lane != null)
                {
                    var laneSession = new SceneSessionState(maxTurns: 2, maxHistoryChars: 2400, maxContextLines: 6);
                    for (int bIdx = 0; bIdx < lane.Batches.Length && !telemetry.BudgetStopped &&
                        !drainAfterCurrentBatch.IsCancellationRequested; bIdx++)
                    {
                        var batch = lane.Batches[bIdx];
                        runCts.Token.ThrowIfCancellationRequested();
                        if (ReadBatchStage(worker, plan.Id, batch.Id) == "complete")
                        {
                            if (selective) continue;
                            var savedTail = ReadBatchContextTail(worker, plan.Id, batch.Id, batch);
                            if (savedTail.Count > 0)
                                laneSession.SeedContextTail(laneSession.GetContextTail().Concat(savedTail));
                            continue;
                        }

                        // Cross-lane resume continuity: if this lane starts mid-section and preceding batch is already complete, seed its tail!
                        if (!selective && laneSession.GetContextTail().Count == 0
                            && batchById.TryGetValue(batch.Id - 1, out var prevSecBatch)
                            && prevSecBatch.Section == batch.Section
                            && ReadBatchStage(worker, plan.Id, prevSecBatch.Id) == "complete")
                        {
                            var crossLaneTail = ReadBatchContextTail(worker, plan.Id, prevSecBatch.Id, prevSecBatch);
                            if (crossLaneTail.Count > 0)
                                laneSession.SeedContextTail(crossLaneTail);
                        }

                        var upcomingLines = !selective && bIdx + 1 < lane.Batches.Length
                            ? lane.Batches[bIdx + 1].Rows
                                .Where(r => !string.IsNullOrWhiteSpace(r.Source))
                                .Take(3)
                                .Select(r => r.Source)
                                .ToList()
                            : null;

                        string guidance = assignments.GetValueOrDefault(batch.Section)?.Guidance ?? "";
                        bool completed = await ProcessBatch(worker, workerId, plan, batch, guidance, promptSuffix,
                            laneSession, upcomingLines, liveGlossary, liveTm, send != null, smartReview, options, profileMap,
                            sendStructured, cooldowns, approveReviewed, fastMode, telemetry, progress, logPath, knownSecrets,
                            AllowWorkerFailover ? concurrency : 0, runCts.Token, drainAfterCurrentBatch, capacity, failedRoutes);
                        if (!completed)
                        {
                            telemetry.BudgetStopped = true;
                            break;
                        }
                    }
                }
                progress?.Report(telemetry.Snapshot(plan.Batches.Length, "",
                    new AgentActivity(workerId, $"وكيل #{workerId}", "انتهى", "", 0, 0,
                        telemetry.BudgetStopped ? "توقّف عند الحد المحدد" : "أنهى جميع المسارات المتاحة",
                        Model: defaultRoute.Model, Profile: defaultRoute.ProfileName)));
            }
            catch (OperationCanceledException) when (runCts.IsCancellationRequested)
            {
                throw;
            }
            catch (BatchRouteException failure) when (workers.Any(id => id != workerId &&
                (!failure.Specialist || !SameRoute(failure.Route, WorkerRoute(id, "translator") with { Model = failure.Route.Model })) &&
                (plan.Settings.ReviewDrafts || !SameRoute(failure.Route, WorkerRoute(id, "translator"))) &&
                (fastMode || !SameRoute(failure.Route, WorkerRoute(id, "reviewer")))))
            {
                // ProcessBatch already handles authorized 503 transfers. Stop this lane
                // at its durable checkpoint so resume preserves order and route consent.
                progress?.Report(telemetry.Snapshot(plan.Batches.Length, "",
                    new AgentActivity(workerId, $"وكيل #{workerId}", "متوقف", "", 0, 0,
                        ProviderErrorSanitizer.SanitizeDiagnostic(failure.InnerException ?? failure, knownSecrets))));
                worker.Execute("UPDATE team_runs SET pause_reason=$p WHERE id=$id",
                    ("$p", ProviderErrorSanitizer.SanitizeDiagnostic(failure.InnerException ?? failure, knownSecrets)), ("$id", plan.Id));
            }
            catch (Exception error)
            {
                Interlocked.CompareExchange(ref fatalError, error is BatchRouteException routeError ? routeError.InnerException : error, null);
                runCts.Cancel();
                throw;
            }
        }, runCts.Token)).ToArray();

        try
        {
            await Task.WhenAll(workerTasks);
        }
        catch when (!cancellation.IsCancellationRequested && fatalError != null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(fatalError).Throw();
        }
        finally
        {
            foreach (var (term, spellings) in liveGlossary.GetConflicts())
            {
                string issue = $"تعارض في تعريب «{term}»: {string.Join(" / ", spellings)}";
                WriteLog(logPath, "Glossary conflict flagged for review.");
                store.Execute("""
                    INSERT INTO team_notes(run_id,batch_id,unit_id,source,issue)
                    SELECT $run,0,'',$term,$issue WHERE NOT EXISTS (
                        SELECT 1 FROM team_notes WHERE run_id=$run AND batch_id=0 AND source=$term AND issue=$issue)
                    """, ("$run", plan.Id), ("$term", term), ("$issue", issue));
            }
        }
        cancellation.ThrowIfCancellationRequested();
        var result = Summary(plan) with { SessionCachedTokens = telemetry.CachedTokens, Capacity = capacity.Snapshot };
        if (drainAfterCurrentBatch.IsCancellationRequested
            && result.Completed < result.Total
            && string.IsNullOrWhiteSpace(result.PauseReason))
        {
            const string drainReason = "أُوقف الفريق مؤقتاً بأمان بعد إتمام الدفعات الجارية.";
            store.Execute("UPDATE team_runs SET pause_reason=$reason WHERE id=$id",
                ("$reason", drainReason), ("$id", plan.Id));
            result = result with { PauseReason = drainReason };
        }
        WriteLog(logPath, $"=== END run={plan.Id} completed={result.Completed}/{result.Total} saved={result.Saved} requests={result.Usage.Requests} tokens={result.Usage.TotalTokens} (in={result.Usage.InputTokens} out={result.Usage.OutputTokens}) ===");
        progress?.Report(result);
        return result;
    }

    private static string FormatRoute(ResolvedRoute route) =>
        route.ProfileName.Length > 0 ? $"{route.ProfileName}/{route.Model}" : route.Model;

    private static (string CooldownKey, string ApiKey) RouteFailureKey(ResolvedRoute route) =>
        (route.CooldownKey, route.Options.ApiKey ?? "");

    private static bool SameRoute(ResolvedRoute a, ResolvedRoute b) =>
        a.CooldownKey == b.CooldownKey && a.Options.ApiKey == b.Options.ApiKey;

    private sealed class BatchRouteException(ResolvedRoute route, bool specialist, Exception cause) : Exception(cause.Message, cause)
    {
        public bool Specialist { get; } = specialist;
        public ResolvedRoute Route { get; } = route;
    }

    private async Task<SupervisorState?> PlanSections(TeamPlan plan, ProviderOptions options,
        Func<TeamRequest, CancellationToken, Task<StructuredResponse>> send, ResolvedRoute route,
        RouteCooldownGate cooldowns, RunTelemetry telemetry,
        LiveGlossary liveGlossary, string[] knownSecrets, CancellationToken cancellation)
    {
        var state = ReadSupervisor(store, plan.Id);
        if (state.InFlight || state.Sections != null) return state;
        var sections = plan.Batches.GroupBy(batch => batch.Section)
            .Select((group, index) => new
            {
                id = "section-" + index,
                name = group.Key,
                rows = group.Sum(batch => batch.Rows.Length),
                sample = string.Join(" | ", group.SelectMany(b => b.Rows).Take(3)
                    .Select(r => r.Source[..Math.Min(r.Source.Length, 120)]))
            }).ToArray();
        var minedTerms = GameTermMiner.ExtractRecurringTerms(plan.Batches, plan.Glossary, maxTerms: 40);
        int workerCount = Math.Max(1, Math.Min(plan.Workers, sections.Length));
        var request = Request(plan, route, 0, "supervisor", new
        {
            sections,
            workers = Enumerable.Range(1, workerCount),
            glossary = plan.Glossary,
            minedTerms = minedTerms.Count > 0
                ? minedTerms.Select(t => new { term = t.Term, hits = t.Count, speaker = t.IsSpeaker ? (bool?)true : null, sample = t.Sample })
                : null
        });
        if (TeamCapacity.ExceedsContext(request, route.Options, sections.Select(section => section.sample)))
        {
            var fallback = new SupervisorState(Sections: new(), WorldBrief: state.WorldBrief,
                Error: "تجاوز طلب الكشّاف ميزانية السياق. وُزّعت الأقسام تلقائياً.");
            WriteSupervisor(store, plan.Id, fallback);
            return fallback;
        }
        string routeKey = route.CooldownKey;
        await cooldowns.WaitIfNeededAsync(routeKey, cancellation);
        if (!ReserveSupervisor(store, plan, options, request, telemetry)) return null;
        StructuredResponse structured;
        try
        {
            structured = await send(request, cancellation);
        }
        catch (Exception error) when (RequestFailure(error))
        {
            cancellation.ThrowIfCancellationRequested();
            WriteSupervisor(store, plan.Id, state with
            {
                InFlight = ProviderRetry.IsAmbiguous(error),
                Error = ProviderErrorSanitizer.SanitizeDiagnostic(error, knownSecrets)
            });
            throw;
        }

        // Even a malformed confirmed response consumes usage. Commit the ledger and
        // the checkpoint together. A local failure leaves the reservation ambiguous.
        void Checkpoint(SupervisorState next)
        {
            store.Execute("BEGIN IMMEDIATE");
            try
            {
                RequireScope(store, plan);
                RecordTokens(store, plan.Id, structured.Tokens, telemetry);
                store.RecordUsage(route.Options.Provider, route.Model, structured.Tokens, request.InputCharacters);
                WriteSupervisor(store, plan.Id, next);
                if (next.WorldBrief.Length > 0) new ProjectSettings(store).WorldBrief = next.WorldBrief;
                store.Execute("COMMIT");
            }
            catch { store.Execute("ROLLBACK"); throw; }
        }

        SupervisorState completed;
        try
        {
            var (parsedSections, worldBrief, discoveredTerms) = ParseSupervisorResponse(structured.Content,
                sections.Select(s => (s.id, s.name)).ToArray(), workerCount);
            var accepted = liveGlossary.TryAddBotTerms(discoveredTerms, isAuthoritative: true);
            completed = new(Sections: parsedSections, WorldBrief: worldBrief,
                AutoGlossary: accepted.Count > 0 ? accepted : null);
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or KeyNotFoundException)
        {
            Checkpoint(state with { InFlight = false, Error = ProviderErrorSanitizer.Describe(ProviderErrorKind.InvalidResponse, true) });
            throw;
        }
        Checkpoint(completed);
        if (completed.AutoGlossary is { Count: > 0 } terms)
            store.SaveBotTerms(terms, "lore-bot");
        return completed;
    }
}
