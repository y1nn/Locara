namespace Locara.Core;

public sealed partial class ProjectService
{
    private readonly record struct ScanCandidate(ResourceEntry Resource, IFormatHandler Format, string Path);

    private sealed record ScanChange(string Path, string Hash, IFormatHandler Format, IReadOnlyList<TextSlot> Slots,
        Dictionary<string, string>? LegacyLocators, string? BundleLocale)
    {
        private FileClassification? quality;
        public FileClassification Quality => quality ??= TextQualityClassifier.ClassifyFile(
            Path, Slots.Select(s => (s.Locator, s.Source)).ToArray(), Format.Name);
    }

    private static (List<ScanCandidate> Primary, List<ScanCandidate> Auxiliary) DiscoverScanCandidates(
        Source input, ResourceIndex resources, IReadOnlyDictionary<string, bool> fileSelection,
        IReadOnlySet<string> userEditedPaths, CancellationToken cancellation)
    {
        var primaryCandidates = new List<ScanCandidate>();
        var auxiliaryCandidates = new List<ScanCandidate>();
        foreach (var resource in resources.Entries)
        {
            cancellation.ThrowIfCancellationRequested();
            var format = input.FormatFor(resource.Path);
            if (format == null) continue;
            string path = input.Key(resource.Path);
            bool isPrimaryTrack = LocaleClassifier.IsDedicatedLocalizationResource(path, format.Name)
                || LocaleClassifier.IsExplicitLocalizationDirectory(path)
                || (fileSelection.TryGetValue(path, out bool explicitInc) && explicitInc)
                || userEditedPaths.Contains(path);
            if (isPrimaryTrack) primaryCandidates.Add(new(resource, format, path));
            else auxiliaryCandidates.Add(new(resource, format, path));
        }
        return (primaryCandidates, auxiliaryCandidates);
    }

    private static string EmptyScanMessage(string engine, IReadOnlyList<ResourceEntry> entries)
    {
        var customArchives = engine == "generic" ? FindProprietaryArchives(entries) : [];
        return engine switch
        {
            "unity" => "هذه لعبة Unity مجمّعة ولا تحتوي على ملفات نصوص مفتوحة؛ نصوصها محزومة داخل حزم ثنائية (.bundle / .assets مثل localization-string-tables-*.bundle) وتحتاج أداة فك حزم Unity أولاً. (تجاهل Locara ملفات محرك Unity الداخلية مثل RuntimeInitializeOnLoads.json تلقائياً لحماية اللعبة وتوفير رصيدك).",
            "unreal" => "هذه لعبة Unreal Engine مجمّعة ولم يُعثر فيها على ملفات .locres أو جداول StringTable غير مشفّرة داخل حزم .pak (إذا كانت الحزم مشفّرة بمفتاح AES يمكنك إدخال المفتاح في الخيارات المتقدمة ثم إعادة الفحص).",
            "gamemaker" => "هذه لعبة GameMaker ولم يُعثر فيها على نصوص بشرية قابلة للترجمة داخل data.win (مقطع STRG) ولا في ملفات خارجية مفتوحة (JSON/CSV/INI/PO/TOML/Lua). قد تكون نصوصها مضمّنة في الشيفرة أو مشفّرة.",
            _ when customArchives.Count > 0 => $"لم يُعثر على ملفات ترجمة مفتوحة. يحتوي المجلد على حزم ثنائية مخصّصة ({string.Join("، ", customArchives)}) — يُرجّح أن اللعبة تستخدم محركاً خاصاً وتخزّن نصوصها داخل ملفات مجمّعة أو مشفّرة غير قياسية.",
            _ => "لم يُعثر على موارد نصية مدعومة في المصدر المختار."
        };
    }

    private sealed record ScanPolicy(
        IReadOnlyDictionary<string, bool> FileSelection, IReadOnlySet<string> UserEditedPaths,
        bool HasEnglishBundle, bool HasPrimaryPathLocale, bool HasPrimaryDedicatedLoc,
        IReadOnlySet<string> ImplicitEnglishLocDirs,
        IReadOnlyDictionary<string, IReadOnlyList<string>> SampleSourcesByPath)
    {
        public bool ShouldInclude(ScanChange change, List<Diagnostic> advisories)
        {
            if (FileSelection.TryGetValue(change.Path, out bool explicitIncluded)) return explicitIncluded;
            if (UserEditedPaths.Contains(change.Path) || change.Format is StarTruckerCatalog) return true;

            var quality = change.Quality;
            string? pathLocale = LocaleClassifier.ExtractPathLocale(change.Path);
            if (change.Format is UnityBundleFormat && HasEnglishBundle
                && change.BundleLocale != null && !LocaleClassifier.IsEnglishLocaleCode(change.BundleLocale))
            {
                advisories.Add(new(change.Path,
                    $"حزمة لغة أخرى ({change.BundleLocale}) — استُبعدت تلقائياً للاكتفاء باللغة الإنجليزية وتوفير رصيدك؛ يمكنك تفعيلها من تبويب «الملفات»."));
            }
            else if (change.Format is not UnityBundleFormat
                && (HasPrimaryPathLocale || ImplicitEnglishLocDirs.Contains(GetNormalizedParentDirectory(change.Path)))
                && pathLocale != null && !LocaleClassifier.IsEnglishLocaleCode(pathLocale))
            {
                advisories.Add(new(change.Path,
                    $"ملف لغة أخرى ({pathLocale}) — استُبعد تلقائياً للاكتفاء باللغة الإنجليزية وتوفير رصيدك؛ يمكنك تفعيله من تبويب «الملفات»."));
            }
            else if (change.Format is not UnityBundleFormat
                && pathLocale == null
                && ImplicitEnglishLocDirs.Contains(GetNormalizedParentDirectory(change.Path))
                && SampleSourcesByPath.TryGetValue(change.Path, out var neutralSamples)
                && LooksLikeNonEnglishSample(neutralSamples))
            {
                advisories.Add(new(change.Path,
                    "ملف لغة أخرى (محتوى غير إنجليزي) — استُبعد تلقائياً للاكتفاء باللغة الإنجليزية وتوفير رصيدك؛ يمكنك تفعيله من تبويب «الملفات»."));
            }
            else if (quality.Verdict == FileQualityVerdict.Technical)
            {
                if (change.Slots.Count > 0)
                {
                    advisories.Add(new(change.Path,
                        $"استُبعد تلقائياً كملف تقني/برمجي ({quality.Reason}) — يمكنك تفعيله من تبويب «الملفات» إذا أردت ترجمته."));
                }
            }
            else if (HasPrimaryDedicatedLoc
                && !LocaleClassifier.IsDedicatedLocalizationResource(change.Path, change.Format.Name)
                && !(LocaleClassifier.IsExplicitLocalizationDirectory(change.Path) && quality.Verdict == FileQualityVerdict.Translatable))
            {
                if (change.Slots.Count > 0)
                {
                    advisories.Add(new(change.Path,
                        "ملف بيانات/إعدادات جانبي — توجد ملفات ترجمة رسمية مخصّصة في المشروع، لذا استُبعد تلقائياً لحماية اللعبة وتوفير رصيدك؛ يمكنك تفعيله من تبويب «الملفات»."));
                }
            }
            else if (quality.Verdict == FileQualityVerdict.Mixed)
            {
                if (change.Slots.Count > 0)
                {
                    advisories.Add(new(change.Path,
                        $"استُبعد تلقائياً كملف مختلط ({quality.Reason}) — يمكنك معاينته وتفعيل نصوصه البشرية فقط من تبويب «الملفات»."));
                }
            }
            else return true;
            return false;
        }
    }
}
