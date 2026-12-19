using System.Text;
using System.Text.Json;

namespace Locara.Core;

public sealed record DiagnosticSample(string Id, string Source, string Probe, DisplayGroup Group);
public sealed record DiagnosticResult(BuildResult Package, DiagnosticSample[] Samples, DiagnosticSlot[] Fonts)
{
    public string TargetLanguageSlot { get; init; } = "";
}

/// <summary>Ephemeral translations. No writes to units, drafts, settings, or game files.</summary>
internal sealed class DiagnosticSelection(DiagnosticSample[] samples, string scan, string scope, string? targetLanguageSlot)
{
    internal DiagnosticSample[] Samples => samples;
    internal string AppliedLanguageSlot { get; set; } = "";
    internal DiagnosticSlots Slots { get; } = new();

    internal BuildDbSnapshot Apply(BuildDbSnapshot db)
    {
        if (db.ScanVersion != scan || db.ScannedSource != scope)
            throw new InvalidOperationException("تغيّر المصدر. أعد فتح التشخيص.");
        return db with
        {
            Units = Units.ToLookup(u => u.Path, StringComparer.Ordinal),
            Diagnostic = Slots, Groups = new(), IncludeClassicUnityRtlPlugin = false,
            UnrealDisplay = UnrealArabicDisplayOptions.Default,
            GameMakerShapeArabic = false, UnityDisplay = db.UnityDisplay with { ShapeArabic = false },
            BlockedCount = 0, TargetLanguageSlot = targetLanguageSlot ?? db.TargetLanguageSlot,
            GettextPoTarget = string.IsNullOrEmpty(targetLanguageSlot ?? db.TargetLanguageSlot) ? db.GettextPoTarget : ""
        };
    }

    internal required Unit[] Units { get; init; }

    internal void Write(string staging, string targetLanguageSlot)
    {
        if (Slots.Items.Count > 0)
            ArabicFontCatalog.WriteLicense(staging, ArabicFontCatalog.Resolve(DiagnosticFont.FontId));
        File.WriteAllText(Path.Combine(staging, "diagnostic.json"), JsonSerializer.Serialize(new
        {
            marker = DiagnosticFont.Marker, targetLanguageSlot, samples, fonts = Slots.Items
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        var notes = new StringBuilder();
        notes.AppendLine("حزمة تشخيص خاصة. استخدم نسخة اختبار من اللعبة ثم استعد الأصل. لا تشارك هذه الحزمة.");
        notes.AppendLine("Private diagnostic build. Use a test copy of the game and restore afterwards. Do not distribute.");
        notes.AppendLine("من المشاركة والاستيراد افتح الخيارات المتقدمة ثم اختر تثبيت حزمة على نسخة أخرى. اختر هذا المجلد ثم نسخة مطابقة. احتفظ بإيصال الاستعادة.");
        notes.AppendLine("Under Share and import, open advanced options and install a package on another copy. Select this folder and a matching copy. Keep the receipt for restoration.");
        string language = targetLanguageSlot.Length == 0 ? "اللغة الأصلية"
            : TargetLanguageSlotService.FormatSlotDisplayLabel(targetLanguageSlot);
        notes.AppendLine($"لغة التشخيص: {language}. اختر هذه اللغة في اللعبة.");
        string englishLanguage = targetLanguageSlot.Length == 0 ? "Original language" : targetLanguageSlot;
        notes.AppendLine($"Diagnostic language: {englishLanguage}. Select this language in the game.");
        notes.AppendLine("قارن النصوص التالية مع اللعبة. الرقم بين F و Z يشير إلى مورد الخط في هذه الحزمة فقط.");
        notes.AppendLine("Compare these samples in the game. A number between F and Z identifies a font resource in this build only.");
        foreach (var sample in samples) notes.AppendLine($"{sample.Group}  {sample.Source}\n{sample.Probe}\n");
        if (Slots.Items.Count == 0) notes.AppendLine("لا توجد ملفات خطوط مستقلة قابلة للترقيم. No individually patchable font files.");
        foreach (var slot in Slots.Items) notes.AppendLine($"{slot.Number:D3}  {slot.Group}  {slot.Resource}");
        File.WriteAllText(Path.Combine(staging, "Diagnostic.txt"), notes.ToString(), Encoding.UTF8);
    }
}

public sealed partial class ProjectService
{
    public const string DiagnosticText = "العربية متصلة 123 Game";
    private const string Probe = "F" + DiagnosticFont.Marker + "Z " + DiagnosticText +
        " — هذا سطر طويل لاختبار اتجاه القراءة والتفاف الكلمات تلقائيًا داخل مساحة العرض المتاحة.";

    public DiagnosticSample[] DiagnosticSamples(CancellationToken cancellation = default)
    {
        var samples = new Dictionary<DisplayGroup, DiagnosticSample>();
        string engine = settings.ScannedEngine;
        // Prefer visible words over template strings. Preserve existing wrapper tags verbatim.
        foreach (var unit in store.DiagnosticCandidates(cancellation))
        {
            cancellation.ThrowIfCancellationRequested();
            string src = unit.Source;
            if (!src.Any(char.IsLetter)) continue;
            var group = DisplayGroups.ClassifyText(unit, engine);
            if (samples.ContainsKey(group)) continue;
            var tags = Tokens.MatchTokens(src, engine);
            string value = Probe;
            if (tags.Count != 0)
            {
                if (tags.Count != 2 || tags[0].Index != 0 || !tags[0].Value.StartsWith('<')
                    || tags[0].Value.StartsWith("</", StringComparison.Ordinal) || !tags[1].Value.StartsWith("</", StringComparison.Ordinal)
                    || tags[1].Index + tags[1].Length != src.Length) continue;
                value = tags[0].Value + Probe + tags[1].Value;
            }
            if (Tokens.Validate(src, value, engine).Length != 0) continue;
            samples.Add(group, new(unit.Id, src, value, group));
            if (samples.Count == 6) break;
        }
        return samples.Values.ToArray();
    }

    public DiagnosticResult BuildDiagnostic(string destination, IReadOnlyList<string>? ids = null, string? password = null,
        CancellationToken cancellation = default, string? targetLanguageSlot = null)
    {
        cancellation.ThrowIfCancellationRequested();
        string scan = settings.ScanVersion, scope = settings.ScannedSource;
        var available = DiagnosticSamples(cancellation).ToDictionary(s => s.Id);
        ids ??= available.Keys.ToArray();
        if (ids.Count == 0) throw new InvalidOperationException("لم نجد سطرًا آمنًا للاختبار. اختر مورد لغة يحتوي على نصوص قابلة للاستبدال.");
        if (ids.Count > 8 || ids.Distinct().Count() != ids.Count || !ids.All(available.ContainsKey))
            throw new InvalidOperationException("تغيّرت عينات التشخيص أو لم تعد متاحة.");
        var selected = ids.Select(id => available[id]).ToArray();
        var rows = store.UnitsByExactIds(ids).ToArray();
        if (rows.Length != ids.Count || rows.Any(row => row.Source != available[row.Id].Source))
            throw new InvalidOperationException("تغيّرت النصوص. أعد فتح التشخيص.");
        foreach (var row in rows) row.Target = available[row.Id].Probe;
        var test = new DiagnosticSelection(selected, scan, scope, targetLanguageSlot) { Units = rows };
        var package = BuildSnapshot(destination, false, password, cancellation, null, overlayOnly: true, test: test);
        return new(package, selected, test.Slots.Items.ToArray()) { TargetLanguageSlot = test.AppliedLanguageSlot };
    }
}
