namespace Locara.Core;

public sealed partial class ProjectService
{
    private sealed class EngineBuildHandlers
    {
        private readonly Source source;
        private readonly ResourceIndex index;
        private readonly BuildDbSnapshot db;
        private readonly IEngineProfile profile;
        private readonly BuildPreparationState state;
        private readonly CancellationToken cancellation;
        private sealed record StandaloneTmpHost(ResourceEntry SettingsEntry, ResourceEntry? FontEntry = null, int FallbackFileId = 0);

        private readonly bool hasI2InIndex;
        private readonly StandaloneTmpHost? standaloneUnityTmpHost;
        private readonly List<ResourceEntry> looseUnityFonts;
        private readonly List<string> allIndexPaths;
        private readonly Dictionary<string, ResourceEntry> indexEntriesByPath = new(StringComparer.OrdinalIgnoreCase);

        public TargetLanguageSlotResolution TargetSlot { get; }
        private string TargetLocale => TargetSlot.EffectiveSlot.LocaleCode;
        public bool HasTargetSlot => TargetLocale.Length > 0;

        public EngineBuildHandlers(Source source, ResourceIndex index, BuildDbSnapshot db, IEngineProfile profile,
            BuildPreparationState state, CancellationToken cancellation)
        {
            this.source = source;
            this.index = index;
            this.db = db;
            this.profile = profile;
            this.state = state;
            this.cancellation = cancellation;

            hasI2InIndex = profile.Name == "unity" && !source.IsArchive
                && index.Entries.Any(e => source.FormatFor(e.Path) is UnityI2Format);
            standaloneUnityTmpHost = profile.Name == "unity" && !source.IsArchive
                && !StarTruckerCatalog.IsGameArchive(source.Path)
                ? FindPatchableUnityTmpHost(source, index)
                : null;
            looseUnityFonts = profile.Name == "unity" && !source.IsArchive
                && !StarTruckerCatalog.IsGameArchive(source.Path)
                && standaloneUnityTmpHost == null
                ? FindPatchableLooseUnityFonts(source, index)
                : [];
            TargetSlot = ResolveTargetLanguageSlotFromSnapshot(source, index, db, cancellation);
            allIndexPaths = HasTargetSlot
                ? index.Entries.Select(e => e.Path).ToList()
                : [];
            if (HasTargetSlot)
            {
                foreach (var e in index.Entries)
                    indexEntriesByPath.TryAdd(e.Path, e);
            }
        }

        private readonly record struct ResourceInput(ResourceEntry Entry, IFormatHandler Format, string Key,
            Dictionary<string, string> Replacements, HashSet<string>? Explicit = null)
        {
            public UnityArabicDisplayOptions Options(UnityArabicDisplayOptions options) =>
                Explicit == null ? options : options with { ShapeArabic = false };
        }

        public void PrepareResource(ResourceEntry entry, IFormatHandler format, string key,
            IEnumerable<Unit> selected, bool hasSelectedUnits)
        {
            bool displaySupported = false;
            if (format is StarTruckerCatalog && selected.Any(unit => ArabicTextEngine.HasArabic(unit.Target)))
            {
                string? unsupported = source.Package.Length == 0
                    ? "اختر مجلد اللعبة لبناء موارد الخط." : StarTruckerDisplay.UnsupportedReason(source.Root, source.Path, cancellation);
                displaySupported = unsupported == null;
                state.Notice = displaySupported
                    ? "تجهيز العرض العربي يغطي جميع نصوص اللعبة المعتمدة (القوائم والحوارات والواجهات)."
                    : "تصدير ملف اللغة فقط. " + unsupported;
            }
            var replacements = new Dictionary<string, string>(StringComparer.Ordinal);
            var sourceByLocator = new Dictionary<string, string>(StringComparer.Ordinal);
            bool shapedLabels = false;
            HashSet<string>? treatments = null;
            foreach (var unit in selected)
            {
                if (ArabicTextEngine.ValidateTokens(unit.Source, unit.Target, profile.Name).Length != 0)
                {
                    state.Blocked++;
                    continue;
                }
                sourceByLocator[unit.Locator] = unit.Source;
                var treatment = db.Groups.Text.Count == 0 || !ArabicTextEngine.HasArabic(unit.Target)
                    || (profile.Name == "unreal" && db.UnrealDisplay.ModeFor(unit.Id) != UnrealDisplayMode.Inherit)
                    ? UnrealDisplayMode.Inherit : db.Groups.Text.GetValueOrDefault(DisplayGroups.ClassifyText(unit, profile.Name));
                if (treatment != UnrealDisplayMode.Inherit)
                {
                    (treatments ??= new(StringComparer.Ordinal)).Add(unit.Locator);
                    string target = unit.Target;
                    if (treatment == UnrealDisplayMode.Shape)
                        target = profile.Name == "unreal" ? new UnrealArabicDisplayOptions(UnrealArabicDisplayOptions.ModeAll).TransformUnit(unit, target)
                            : ArabicTextEngine.Shape(target);
                    if (treatment == UnrealDisplayMode.AnchorLeft)
                        target = new UnrealArabicDisplayOptions(AnchorUiLeft: true).TransformUnit(unit, target);
                    if (Tokens.Validate(unit.Source, target, profile.Name).Length != 0)
                        throw new InvalidDataException("غيّرت قاعدة العرض وسوم التنسيق. اختر الترتيب المنطقي.");
                    replacements.Add(unit.Locator, target);
                    if (displaySupported) shapedLabels = true;
                }
                else if (profile.Name == "unreal" && !db.UnrealDisplay.IsDefault && ArabicTextEngine.HasArabic(unit.Target))
                    replacements.Add(unit.Locator, db.UnrealDisplay.TransformUnit(unit, unit.Target));
                else if (!displaySupported || !ArabicTextEngine.HasArabic(unit.Target))
                    replacements.Add(unit.Locator, unit.Target);
                else if (StarTruckerDisplay.Supports(unit))
                {
                    replacements.Add(unit.Locator, ArabicTextEngine.Shape(unit.Target));
                    shapedLabels = true;
                }
                else state.Blocked++;
            }
            if (replacements.Count > 0) state.Resources.Add(new(key, replacements.Count));

            // Some writers shape an entire resource in one pass. For mixed resources
            // prepare the remaining inherited rows once and disable the second pass.
            if (treatments != null && !source.IsArchive)
            {
                foreach (var loc in replacements.Keys.Where(k => !treatments.Contains(k)).ToArray())
                {
                    string value = replacements[loc];
                    if (!ArabicTextEngine.HasArabic(value)) continue;
                    if (format is GameMakerDataWinFormat && db.GameMakerShapeArabic)
                        replacements[loc] = ArabicTextEngine.Shape(value);
                    if (profile.Name == "unity" && db.UnityDisplay.ShapeArabic
                        && (format is UnityI2Format or UnityAssetsFormat || format is UnityBundleFormat && !hasI2InIndex))
                        replacements[loc] = loc.Contains(":ini:", StringComparison.Ordinal) ?
                            ArabicTextEngine.Shape(value) : db.UnityDisplay.TransformArabic(value);
                }
            }
            var input = new ResourceInput(entry, format, key, replacements, treatments);
            string? fallbackTarget = FindUntranslatedSlotFallback(input, hasSelectedUnits);
            if (!source.IsArchive && replacements.Count == 0 && !hasSelectedUnits && fallbackTarget == null)
                return;

            if (TryHandleUnityI2(input) || TryHandleUnityAssets(input) || TryHandleGameMakerDataWin(input)
                || TryHandleUnrealStringTable(input) || TryHandleUnrealPak(input))
                return;

            if (fallbackTarget != null)
            {
                QueueUntranslatedSlotFallback(input, fallbackTarget);
                return;
            }

            ApplyResource(input, sourceByLocator, shapedLabels);
        }

        private string? FindUntranslatedSlotFallback(ResourceInput input, bool hasSelectedUnits)
        {
            if (db.Diagnostic == null && HasTargetSlot && db.Units.Count > 0 && input.Replacements.Count == 0 && !hasSelectedUnits
                && db.ActiveUnitFilePaths.Contains(input.Key)
                && input.Format is not (UnityI2Format or UnityAssetsFormat or GameMakerDataWinFormat
                    or UnrealStringTableFormat or UnrealPakFormat or StarTruckerCatalog or UnityBundleFormat))
            {
                string? candidateTarget = TargetLanguageSlotService.ResolveSiblingTargetPath(
                    input.Entry.Path, TargetLocale, allIndexPaths, out bool candidateExists);
                if (candidateExists && !string.IsNullOrWhiteSpace(candidateTarget)
                    && !candidateTarget.Equals(input.Entry.Path, StringComparison.OrdinalIgnoreCase))
                    return candidateTarget;
            }
            return null;
        }

        private void VerifyScannedHash(string key, string hash)
        {
            if (db.Scanned.GetValueOrDefault(key) != hash)
                throw new InvalidOperationException("تغير المورد منذ الفحص — " + key);
        }

        private string RecordStreamedOriginal(ResourceInput input)
        {
            string hash = input.Entry.Hash(cancellation);
            VerifyScannedHash(input.Key, hash);
            state.RecordExpectedOriginal(input.Entry.Path, hash);
            return hash;
        }

        private bool TryHandleUnityI2(ResourceInput input)
        {
            if (input.Format is not UnityI2Format || source.IsArchive) return false;

            string beforeI2 = RecordStreamedOriginal(input);
            if (input.Replacements.Count == 0) return true;

            bool hasArabicI2 = input.Replacements.Values.Any(ArabicTextEngine.HasArabic);
            string? i2TargetLocale = HasTargetSlot ? TargetLocale : null;
            if (state.ReserveStreamedRewrite != null && state.CommitStreamedRewrite != null)
            {
                string stagedPath = state.ReserveStreamedRewrite(input.Entry);
                var matches = db.Diagnostic == null ? null : new HashSet<string>(StringComparer.Ordinal);
                UnityI2Format.ApplyToFile(ResolveDiskPath(source.Path, input.Entry.Path), stagedPath, input.Replacements, db.DisplayFont, cancellation, out bool patchedI2Tmp, input.Options(db.UnityDisplay), targetLocaleCode: i2TargetLocale, diagnosticMatches: matches);
                if (matches != null && !matches.SetEquals(input.Replacements.Keys))
                    throw DiagnosticSlotUnavailable(TargetLocale);
                if (patchedI2Tmp) state.UnityTmpPatchedInResource = true;
                string afterI2 = PackageInstaller.FileHash(stagedPath, cancellation);
                if (beforeI2 == afterI2) return true;
                state.ExpectedHashes[input.Entry.Path] = afterI2;
                state.Changes.Add(new(input.Entry.Path, beforeI2, afterI2));
                state.CommitStreamedRewrite(input.Entry, stagedPath);
            }
            else
            {
                state.Changes.Add(new(input.Entry.Path, beforeI2, beforeI2 + ":pending"));
                if (hasArabicI2 && standaloneUnityTmpHost is { FontEntry: null }
                    && input.Entry.Path.Equals(standaloneUnityTmpHost.SettingsEntry.Path, StringComparison.OrdinalIgnoreCase))
                    state.UnityTmpPatchedInResource = true;
            }
            if (HasTargetSlot) state.TargetSlotApplied = true;
            if (hasArabicI2) state.I2ArabicUpdated = true;
            return true;
        }

        private bool TryHandleUnityAssets(ResourceInput input)
        {
            if (input.Format is not UnityAssetsFormat || source.IsArchive) return false;

            string beforeAssets = RecordStreamedOriginal(input);
            if (input.Replacements.Count == 0) return true;
            if (HasTargetSlot)
            {
                state.RecordSkippedUnroutable(input.Entry.Path, input.Key);
                return true;
            }

            bool hasArabicAsset = input.Replacements.Values.Any(ArabicTextEngine.HasArabic);
            if (hasArabicAsset) state.AnyNonI2UnityArabic = true;
            if (state.ReserveStreamedRewrite != null && state.CommitStreamedRewrite != null)
            {
                string stagedPath = state.ReserveStreamedRewrite(input.Entry);
                UnityAssetsFormat.ApplyToFile(
                    ResolveDiskPath(source.Path, input.Entry.Path), stagedPath, input.Replacements, db.DisplayFont, input.Options(db.UnityDisplay),
                    applyShaping: db.UnityDisplay.ShapeArabic, cancellation, out bool patchedAssetTmp);
                if (patchedAssetTmp) state.UnityTmpPatchedInResource = true;
                string afterAssets = PackageInstaller.FileHash(stagedPath, cancellation);
                if (beforeAssets == afterAssets) return true;
                state.ExpectedHashes[input.Entry.Path] = afterAssets;
                state.Changes.Add(new(input.Entry.Path, beforeAssets, afterAssets));
                state.CommitStreamedRewrite(input.Entry, stagedPath);
            }
            else
            {
                state.Changes.Add(new(input.Entry.Path, beforeAssets, beforeAssets + ":pending"));
                if (hasArabicAsset && standaloneUnityTmpHost is { FontEntry: null }
                    && input.Entry.Path.Equals(standaloneUnityTmpHost.SettingsEntry.Path, StringComparison.OrdinalIgnoreCase))
                    state.UnityTmpPatchedInResource = true;
            }
            if (hasArabicAsset) state.UnityAssetsArabicUpdated = true;
            return true;
        }

        private bool TryHandleGameMakerDataWin(ResourceInput input)
        {
            if (input.Format is not GameMakerDataWinFormat || source.IsArchive) return false;

            string beforeGm = RecordStreamedOriginal(input);
            if (input.Replacements.Count == 0) return true;
            if (HasTargetSlot)
            {
                state.RecordSkippedUnroutable(input.Entry.Path, input.Key);
                return true;
            }

            if (state.ReserveStreamedRewrite != null && state.CommitStreamedRewrite != null)
            {
                string stagedPath = state.ReserveStreamedRewrite(input.Entry);
                GameMakerDataWinFormat.ApplyToFile(
                    ResolveDiskPath(source.Path, input.Entry.Path), stagedPath, input.Replacements,
                    shapeArabic: input.Explicit == null && db.GameMakerShapeArabic, cancellation: cancellation);
                string afterGm = PackageInstaller.FileHash(stagedPath, cancellation);
                if (beforeGm == afterGm) return true;
                state.ExpectedHashes[input.Entry.Path] = afterGm;
                state.Changes.Add(new(input.Entry.Path, beforeGm, afterGm));
                state.CommitStreamedRewrite(input.Entry, stagedPath);
            }
            else
            {
                state.Changes.Add(new(input.Entry.Path, beforeGm, beforeGm + ":pending"));
            }
            return true;
        }

        private bool TryHandleUnrealStringTable(ResourceInput input)
        {
            if (input.Format is not UnrealStringTableFormat || source.IsArchive) return false;

            string fullUa = ResolveDiskPath(source.Path, input.Entry.Path);
            string rawBeforeUa = input.Entry.Hash(cancellation);
            string pairFingerprint = UnrealStringTableFormat.ComputePairFingerprint(fullUa, rawBeforeUa, cancellation);
            VerifyScannedHash(input.Key, pairFingerprint);
            // Real on-disk .uasset SHA-256 (not the composite fingerprint) so readBack / PackageInstaller verification match file bytes.
            state.RecordExpectedOriginal(input.Entry.Path, rawBeforeUa);
            if (input.Replacements.Count == 0) return true;
            if (HasTargetSlot)
            {
                state.RecordSkippedUnroutable(input.Entry.Path, input.Key);
                return true;
            }

            string fullUexp = Path.ChangeExtension(fullUa, ".uexp");
            byte[] origUa = File.ReadAllBytes(fullUa);
            byte[]? origUexp = File.Exists(fullUexp) ? File.ReadAllBytes(fullUexp) : null;
            var (newUa, newUexp, stChanged) = UnrealStringTableFormat.ApplyPair(origUa, origUexp, input.Replacements);
            if (!stChanged) return true;

            string afterUa = Identity.Hash(newUa);
            state.ExpectedHashes[input.Entry.Path] = afterUa;
            state.Changes.Add(new(input.Entry.Path, rawBeforeUa, afterUa));
            state.StageChange?.Invoke(input.Entry, newUa);

            if (newUexp != null && origUexp != null)
            {
                string uexpRel = Identity.SafePath(Path.ChangeExtension(input.Entry.Path, ".uexp"));
                string beforeUexp = Identity.Hash(origUexp);
                state.CompanionUexpDeliveries.Add(new(uexpRel, beforeUexp, newUexp));
            }
            return true;
        }

        private bool TryHandleUnrealPak(ResourceInput input)
        {
            if (input.Format is not UnrealPakFormat || source.IsArchive) return false;

            string beforePak = RecordStreamedOriginal(input);
            if (input.Replacements.Count == 0) return true;

            string fullPak = ResolveDiskPath(source.Path, input.Entry.Path);
            if (UnrealPakFormat.HasCompanionUtoc(fullPak))
            {
                if (state.ReserveStreamedRewrite != null && state.CommitStreamedRewrite != null)
                {
                    var (_, _, _, patched, _, _) = UnrealPakFormat.BuildPatchedLocresEntries(
                        fullPak, input.Replacements, db.DisplayFont, cancellation, source.UnrealAesKey,
                        targetLocaleCode: HasTargetSlot ? TargetLocale : null, displayGroups: db.Groups, diagnostic: db.Diagnostic);
                    VerifyDiagnosticPakDelivery(input.Replacements, patched);
                    if (patched.Count == 0) return true;
                    string stagedPath = state.ReserveStreamedRewrite(input.Entry);
                    UnrealPakCodec.PatchExistingPak(fullPak, stagedPath, patched, cancellation, source.UnrealAesKey);
                    string afterPak = PackageInstaller.FileHash(stagedPath, cancellation);
                    if (beforePak == afterPak) return true;
                    state.ExpectedHashes[input.Entry.Path] = afterPak;
                    state.Changes.Add(new(input.Entry.Path, beforePak, afterPak));
                    state.CommitStreamedRewrite(input.Entry, stagedPath);
                }
                else
                {
                    state.Changes.Add(new(input.Entry.Path, beforePak, beforePak + ":pending"));
                }
                if (HasTargetSlot) state.TargetSlotApplied = true;
                state.UnrealIoStorePatched = true;
                return true;
            }

            string patchRelPath = UnrealPakFormat.PatchPakRelativePathFor(input.Entry.Path);
            if (!state.UnrealPatchGroups.TryGetValue(patchRelPath, out var group))
            {
                group = [];
                state.UnrealPatchGroups[patchRelPath] = group;
            }
            group.Add((fullPak, input.Replacements));
            return true;
        }

        private void VerifyDiagnosticPakDelivery(IReadOnlyDictionary<string, string> replacements, List<UnrealPakPatchFile> patched)
        {
            if (db.Diagnostic == null || !HasTargetSlot) return;
            foreach (var (locator, sample) in replacements)
            {
                if (!UnrealPakFormat.TrySplitPakLocator(locator, out string entryPath, out string innerLocator)
                    || !patched.Any(file => IsDiagnosticLocresTarget(entryPath, file.RelativePath)
                        && UnrealLocresFormat.Instance.Extract(file.Bytes).Any(slot => slot.Locator == innerLocator && slot.Source == sample)))
                    throw DiagnosticSlotUnavailable(TargetLocale);
            }
        }

        private bool IsDiagnosticLocresTarget(string sourcePath, string targetPath)
        {
            string[] original = sourcePath.Split('/');
            string[] target = targetPath.Split('/');
            if (original.Length != target.Length || !targetPath.EndsWith(".locres", StringComparison.OrdinalIgnoreCase))
                return false;
            int differences = 0;
            for (int i = 0; i < original.Length; i++)
            {
                if (original[i].Equals(target[i], StringComparison.OrdinalIgnoreCase)) continue;
                if (!TargetLanguageSlotService.LocalesMatch(target[i], TargetLocale)) return false;
                differences++;
            }
            return differences == 1;
        }

        private void QueueUntranslatedSlotFallback(ResourceInput input, string fallbackTarget)
        {
            indexEntriesByPath.TryGetValue(fallbackTarget, out var existingTarget);
            string actualTargetPath = existingTarget?.Path ?? fallbackTarget;
            string targetBefore = existingTarget != null ? existingTarget.Hash(cancellation) : "";
            if (input.Format is GodotTranslationFormat)
            {
                byte[] fallbackSourceBytes = input.Entry.Read(cancellation);
                string beforeGodot = Identity.Hash(fallbackSourceBytes);
                VerifyScannedHash(input.Key, beforeGodot);
                state.RecordExpectedOriginal(input.Entry.Path, beforeGodot);
                byte[] fallbackBytes = GodotTranslationFormat.Instance.ApplyWithLocaleOverride(
                    fallbackSourceBytes, input.Replacements, TargetLocale);
                string targetAfter = Identity.Hash(fallbackBytes);
                string? stagedFallbackPath = null;
                if (targetBefore != targetAfter && state.ReserveStreamedRewrite != null && state.CommitStreamedRewrite != null)
                {
                    var targetPlaceholder = existingTarget ?? new ResourceEntry(actualTargetPath, 0, (_, _) => { });
                    stagedFallbackPath = state.ReserveStreamedRewrite(targetPlaceholder);
                    File.WriteAllBytes(stagedFallbackPath, fallbackBytes);
                }
                state.DeferredUntranslatedSlotFallbacks.Add(new(existingTarget, actualTargetPath, targetBefore, targetAfter, null, stagedFallbackPath));
            }
            else
            {
                string beforeFallback = input.Entry.Hash(cancellation);
                VerifyScannedHash(input.Key, beforeFallback);
                state.RecordExpectedOriginal(input.Entry.Path, beforeFallback);
                state.DeferredUntranslatedSlotFallbacks.Add(new(existingTarget, actualTargetPath, targetBefore, beforeFallback, input.Entry, null));
            }
        }

        private void ApplyResource(ResourceInput input, Dictionary<string, string> sourceByLocator, bool shapedLabels)
        {
            byte[]? original = input.Replacements.Count == 0 ? null : input.Entry.Read(cancellation);
            string before = original == null ? input.Entry.Hash(cancellation) : Identity.Hash(original);
            VerifyScannedHash(input.Key, before);
            state.RecordExpectedOriginal(input.Entry.Path, before);
            if (original == null) return;

            bool hasNonI2UnityArabic = profile.Name == "unity" && !source.IsArchive && input.Replacements.Values.Any(ArabicTextEngine.HasArabic);
            bool shapeBundleOrLooseUnity = profile.Name == "unity" && !source.IsArchive
                && !hasI2InIndex && db.UnityDisplay.ShapeArabic && !(input.Explicit != null && input.Format is UnityBundleFormat)
                && input.Replacements.Values.Any(ArabicTextEngine.HasArabic);

            if (TryHandleUnityBundle(input, original, hasNonI2UnityArabic, shapeBundleOrLooseUnity)
                || TryHandleGodotTargetSlot(input, original))
                return;

            byte[] rewritten = RewriteResource(input, original, sourceByLocator, shapeBundleOrLooseUnity, out var effectiveReplacements);
            bool redirectingPotToSiblingPo = input.Format is PoFormat && !source.IsArchive && LocaleClassifier.IsGettextTemplate(input.Key)
                && db.GettextPoTarget.Length > 0
                && !db.GettextPoTarget.Equals("pot-only", StringComparison.OrdinalIgnoreCase)
                && !db.GettextPoTarget.Equals("export-ar", StringComparison.OrdinalIgnoreCase);
            if (input.Format is PoFormat && !source.IsArchive && LocaleClassifier.IsGettextTemplate(input.Key)
                && db.GettextPoTarget.Length > 0
                && !db.GettextPoTarget.Equals("pot-only", StringComparison.OrdinalIgnoreCase))
            {
                if (hasNonI2UnityArabic) state.AnyNonI2UnityArabic = true;
                state.GettextPotDeliveries.Add(new(input.Entry.Path, effectiveReplacements, rewritten));
                if (redirectingPotToSiblingPo || HasTargetSlot || TargetSlot.SavedSlotUnavailable) return;
            }

            if (HasTargetSlot && input.Format is not StarTruckerCatalog && !redirectingPotToSiblingPo)
            {
                ApplySiblingSlot(input, effectiveReplacements, rewritten, hasNonI2UnityArabic);
                return;
            }

            if (hasNonI2UnityArabic) state.AnyNonI2UnityArabic = true;
            string after = Identity.Hash(rewritten);
            if (before == after || state.HasRecordedChange(input.Entry.Path)) return;
            state.ArabicDisplay |= shapedLabels;
            state.ExpectedHashes[input.Entry.Path] = after;
            state.Changes.Add(new(input.Entry.Path, before, after));
            state.StageChange?.Invoke(input.Entry, rewritten);
            if (input.Format is UnityBundleFormat)
            {
                state.BundleUpdates.Add(new UnityAddressablesCatalog.BundleUpdate(
                    input.Entry.Path,
                    UnityBundleFormat.ComputeUncompressedCrc32(original),
                    checked((uint)original.Length),
                    UnityBundleFormat.ComputeUncompressedCrc32(rewritten),
                    checked((uint)rewritten.Length)));
            }
        }

        private byte[] RewriteResource(ResourceInput input, byte[] original, Dictionary<string, string> sourceByLocator,
            bool shapeBundleOrLooseUnity, out Dictionary<string, string> effectiveReplacements)
        {
            bool hasUnityFontTarget = standaloneUnityTmpHost != null || looseUnityFonts.Count > 0;
            byte[] rewritten;
            effectiveReplacements = input.Replacements;
            if (input.Format is UnityBundleFormat bundleFmt && shapeBundleOrLooseUnity)
            {
                rewritten = bundleFmt.ApplyWithDisplay(original, input.Replacements, db.UnityDisplay);
            }
            else if (shapeBundleOrLooseUnity && input.Format is not StarTruckerCatalog)
            {
                bool conservativeSingleLineWrap = !hasUnityFontTarget
                    && db.UnityDisplay.WrapMode.Equals("auto", StringComparison.OrdinalIgnoreCase);
                HashSet<string>? locTxtQuoted = input.Format is LocalizationTextFormat
                    ? LocalizationTextFormat.GetQuotedLocators(original)
                    : null;
                var shapedMap = new Dictionary<string, string>(input.Replacements.Count, StringComparer.Ordinal);
                foreach (var (loc, val) in input.Replacements)
                {
                    bool singleLineFormatOnly = input.Format is IniFormat
                        || (locTxtQuoted != null && !locTxtQuoted.Contains(loc));
                    if (input.Explicit?.Contains(loc) == true || !ArabicTextEngine.HasArabic(val))
                    {
                        shapedMap[loc] = val;
                    }
                    else if (singleLineFormatOnly)
                    {
                        shapedMap[loc] = ArabicTextEngine.Shape(val);
                    }
                    else if (conservativeSingleLineWrap)
                    {
                        string srcText = sourceByLocator.GetValueOrDefault(loc, "");
                        int visibleLen = Tokens.ReplaceTokens(val, _ => "").Length;
                        bool multiLineOrLong = srcText.Contains('\n') || val.Contains('\n') || visibleLen > 65;
                        shapedMap[loc] = multiLineOrLong
                            ? ArabicTextEngine.WrapAndShape(val, 48)
                            : ArabicTextEngine.Shape(val);
                    }
                    else
                    {
                        shapedMap[loc] = db.UnityDisplay.TransformArabic(val);
                    }
                }
                effectiveReplacements = shapedMap;
                rewritten = Formats.Apply(original, input.Format, shapedMap, db.ExtractionRules.GetValueOrDefault(input.Key));
            }
            else
            {
                rewritten = Formats.Apply(original, input.Format, input.Replacements, db.ExtractionRules.GetValueOrDefault(input.Key));
            }
            return rewritten;
        }

        private void ApplySiblingSlot(ResourceInput input, Dictionary<string, string> effectiveReplacements,
            byte[] rewritten, bool hasNonI2UnityArabic)
        {
            string? targetRelPath = TargetLanguageSlotService.ResolveSiblingTargetPath(
                input.Entry.Path, TargetLocale, allIndexPaths, out bool targetExists);
            if (!string.IsNullOrWhiteSpace(targetRelPath)
                && !targetRelPath.Equals(input.Entry.Path, StringComparison.OrdinalIgnoreCase))
            {
                if (hasNonI2UnityArabic) state.AnyNonI2UnityArabic = true;
                var existingTarget = targetExists
                    ? index.Entries.FirstOrDefault(e => e.Path.Equals(targetRelPath, StringComparison.OrdinalIgnoreCase))
                    : null;
                string actualTargetPath = existingTarget?.Path ?? targetRelPath;
                string targetBefore;
                byte[] targetBytes;
                if (input.Format is PoFormat poFmt && existingTarget != null)
                {
                    byte[] targetOrig = existingTarget.Read(cancellation);
                    targetBefore = Identity.Hash(targetOrig);
                    if (db.Diagnostic != null)
                    {
                        var targetLocators = poFmt.Extract(targetOrig).Select(slot => slot.Locator).ToHashSet(StringComparer.Ordinal);
                        if (!effectiveReplacements.Keys.All(targetLocators.Contains))
                            throw DiagnosticSlotUnavailable(TargetLocale);
                    }
                    targetBytes = poFmt.Apply(targetOrig, effectiveReplacements, preserveLanguage: true);
                }
                else
                {
                    targetBefore = existingTarget != null ? existingTarget.Hash(cancellation) : "";
                    targetBytes = rewritten;
                }
                string targetAfter = Identity.Hash(targetBytes);
                if (targetBefore != targetAfter
                    && !state.HasRecordedChange(actualTargetPath))
                {
                    state.ExpectedHashes[actualTargetPath] = targetAfter;
                    state.Changes.Add(new(actualTargetPath, targetBefore, targetAfter));
                    state.StageChange?.Invoke(existingTarget ?? ResourceEntry.FromBytes(actualTargetPath, targetBytes), targetBytes);
                    state.TargetSlotApplied = true;
                }
                return;
            }
            state.RecordSkippedUnroutable(input.Entry.Path, input.Key);
        }

        private bool TryHandleUnityBundle(ResourceInput input, byte[] original, bool hasNonI2UnityArabic, bool shapeBundleOrLooseUnity)
        {
            if (!HasTargetSlot || input.Format is not UnityBundleFormat targetBundleFmt) return false;

            var targetBundleEntry = FindSiblingUnityBundleEntry(input.Entry, TargetLocale, index, allIndexPaths, cancellation);
            if (targetBundleEntry != null)
            {
                if (hasNonI2UnityArabic) state.AnyNonI2UnityArabic = true;
                byte[] targetOrigBytes = targetBundleEntry.Read(cancellation);
                string targetBefore = Identity.Hash(targetOrigBytes);
                var matches = db.Diagnostic == null ? null : new HashSet<string>(StringComparer.Ordinal);
                byte[] targetRewritten = targetBundleFmt.ApplyToSiblingLocaleBundle(
                    original, targetOrigBytes, input.Replacements, shapeBundleOrLooseUnity ? db.UnityDisplay : null, diagnosticMatches: matches);
                if (matches != null && !matches.SetEquals(input.Replacements.Keys))
                    throw DiagnosticSlotUnavailable(TargetLocale);
                string targetAfter = Identity.Hash(targetRewritten);
                if (targetBefore != targetAfter
                    && !state.HasRecordedChange(targetBundleEntry.Path))
                {
                    state.ExpectedHashes[targetBundleEntry.Path] = targetAfter;
                    state.Changes.Add(new(targetBundleEntry.Path, targetBefore, targetAfter));
                    state.StageChange?.Invoke(targetBundleEntry, targetRewritten);
                    state.BundleUpdates.Add(new UnityAddressablesCatalog.BundleUpdate(
                        targetBundleEntry.Path,
                        UnityBundleFormat.ComputeUncompressedCrc32(targetOrigBytes),
                        checked((uint)targetOrigBytes.Length),
                        UnityBundleFormat.ComputeUncompressedCrc32(targetRewritten),
                        checked((uint)targetRewritten.Length)));
                    state.TargetSlotApplied = true;
                }
                return true;
            }
            state.RecordSkippedUnroutable(input.Entry.Path, input.Key);
            return true;
        }

        private bool TryHandleGodotTargetSlot(ResourceInput input, byte[] original)
        {
            if (!HasTargetSlot || input.Format is not GodotTranslationFormat) return false;

            string? targetRelPath = TargetLanguageSlotService.ResolveSiblingTargetPath(
                input.Entry.Path, TargetLocale, allIndexPaths, out bool targetExists);
            if (!string.IsNullOrWhiteSpace(targetRelPath)
                && !targetRelPath.Equals(input.Entry.Path, StringComparison.OrdinalIgnoreCase))
            {
                byte[] targetBytes = GodotTranslationFormat.Instance.ApplyWithLocaleOverride(
                    original, input.Replacements, TargetLocale);
                var existingTarget = targetExists
                    ? index.Entries.FirstOrDefault(e => e.Path.Equals(targetRelPath, StringComparison.OrdinalIgnoreCase))
                    : null;
                string actualTargetPath = existingTarget?.Path ?? targetRelPath;
                string targetBefore = existingTarget != null ? existingTarget.Hash(cancellation) : "";
                string targetAfter = Identity.Hash(targetBytes);
                if (targetBefore != targetAfter
                    && !state.HasRecordedChange(actualTargetPath))
                {
                    state.ExpectedHashes[actualTargetPath] = targetAfter;
                    state.Changes.Add(new(actualTargetPath, targetBefore, targetAfter));
                    state.StageChange?.Invoke(existingTarget ?? ResourceEntry.FromBytes(actualTargetPath, targetBytes), targetBytes);
                    state.TargetSlotApplied = true;
                }
                return true;
            }
            state.RecordSkippedUnroutable(input.Entry.Path, input.Key);
            return true;
        }

        public void ApplyCompanionUexpDeliveries()
        {
            foreach (var (uexpRel, beforeUexp, newUexp) in state.CompanionUexpDeliveries)
            {
                string afterUexp = Identity.Hash(newUexp);
                state.ExpectedHashes[uexpRel] = afterUexp;
                state.Changes.Add(new(uexpRel, beforeUexp, afterUexp));
                state.StageChange?.Invoke(ResourceEntry.FromBytes(uexpRel, newUexp), newUexp);
            }
        }

        public void ApplyGettextPotDeliveries()
        {
            if (!source.IsArchive && state.GettextPotDeliveries.Count > 0)
            {
                var poFormat = new PoFormat();
                foreach (var (potPath, effReplacements, rewrittenPotBytes) in state.GettextPotDeliveries)
                {
                    if (db.GettextPoTarget.Equals("export-ar", StringComparison.OrdinalIgnoreCase))
                    {
                        string dir = Path.GetDirectoryName(potPath)?.Replace('\\', '/') ?? "";
                        string stem = Path.GetFileNameWithoutExtension(potPath);
                        string dropInPath = string.IsNullOrEmpty(dir) ? $"{stem}_ar.po" : $"{dir}/{stem}_ar.po";
                        string afterHash = Identity.Hash(rewrittenPotBytes);
                        state.ExpectedHashes[dropInPath] = afterHash;
                        state.Changes.Add(new(dropInPath, "", afterHash));
                        state.StageChange?.Invoke(ResourceEntry.FromBytes(dropInPath, rewrittenPotBytes), rewrittenPotBytes);
                        state.GettextPoDelivered = true;
                        string poNote = $"تم تصدير ملف Gettext عربي جاهز ({Path.GetFileName(dropInPath)}) بجانب القالب.";
                        state.AppendNotice(poNote);
                    }
                    else
                    {
                        var siblingEntry = index.Entries.FirstOrDefault(e =>
                            e.Path.Equals(db.GettextPoTarget, StringComparison.OrdinalIgnoreCase)
                            || source.Key(e.Path).Equals(db.GettextPoTarget, StringComparison.OrdinalIgnoreCase))
                            ?? throw new InvalidOperationException("تغيرت قائمة الموارد أو لم يُعثر على موارد مدعومة. أعد الفحص.");
                        if (!state.HasRecordedChange(siblingEntry.Path))
                        {
                            byte[] siblingOrig = siblingEntry.Read(cancellation);
                            string siblingBefore = Identity.Hash(siblingOrig);
                            string siblingKey = source.Key(siblingEntry.Path);
                            if (db.Scanned.TryGetValue(siblingKey, out string? scannedSibling) && scannedSibling != siblingBefore)
                                throw new InvalidOperationException("تغير المورد منذ الفحص — " + siblingKey);
                            byte[] siblingRewritten = poFormat.Apply(siblingOrig, effReplacements, preserveLanguage: true);
                            string siblingAfter = Identity.Hash(siblingRewritten);
                            if (siblingBefore != siblingAfter)
                            {
                                state.ExpectedHashes[siblingEntry.Path] = siblingAfter;
                                state.Changes.Add(new(siblingEntry.Path, siblingBefore, siblingAfter));
                                state.StageChange?.Invoke(siblingEntry, siblingRewritten);
                                state.GettextPoDelivered = true;
                                string poNote = $"تم تطبيق الترجمة العربية على ملف اللغة ({Path.GetFileName(siblingEntry.Path)}) مع الحفاظ على ترويسته الأصلية — اختر تلك اللغة من إعدادات اللعبة لتظهر العربية.";
                                state.AppendNotice(poNote);
                            }
                        }
                    }
                }
            }
        }

        public void ApplyDeferredUntranslatedSlotFallbacks()
        {
            if (state.Resources.Count > 0 && state.DeferredUntranslatedSlotFallbacks.Count > 0)
            {
                foreach (var fallback in state.DeferredUntranslatedSlotFallbacks)
                {
                    if (fallback.TargetBefore == fallback.TargetAfter || state.HasRecordedChange(fallback.ActualTargetPath))
                        continue;
                    if (state.ReserveStreamedRewrite != null && state.CommitStreamedRewrite != null)
                    {
                        var targetEntry = fallback.ExistingTarget ?? new ResourceEntry(fallback.ActualTargetPath, 0, (_, _) => { });
                        string stagedPath;
                        if (fallback.StagedFilePath != null)
                        {
                            stagedPath = fallback.StagedFilePath;
                        }
                        else
                        {
                            stagedPath = state.ReserveStreamedRewrite(targetEntry);
                            using var fs = File.Create(stagedPath);
                            string copiedHash = fallback.SourceEntry!.CopyAndHash(fs, cancellation);
                            if (copiedHash != fallback.TargetAfter)
                                throw new InvalidOperationException("تغير المورد منذ الفحص — " + fallback.SourceEntry.Path);
                        }
                        state.CommitStreamedRewrite(targetEntry, stagedPath);
                    }
                    state.ExpectedHashes[fallback.ActualTargetPath] = fallback.TargetAfter;
                    state.Changes.Add(new(fallback.ActualTargetPath, fallback.TargetBefore, fallback.TargetAfter));
                    state.TargetSlotApplied = true;
                }
            }
        }

        public void ApplyUnrealPatchGroups()
        {
            if (!source.IsArchive && state.UnrealPatchGroups.Count > 0)
            {
                var unrealFont = ArabicFontCatalog.ResolveForUnreal(db.DisplayFont).Choice;
                var patchFileNames = new List<string>();
                bool anySigBesideSource = false;
                bool unrealPatchGenerated = false;
                foreach (var (patchRelPath, group) in state.UnrealPatchGroups)
                {
                    cancellation.ThrowIfCancellationRequested();
                    patchFileNames.Add(Path.GetFileName(patchRelPath));
                    if (group.Any(g => File.Exists(Path.ChangeExtension(g.SourcePakPath, ".sig"))))
                        anySigBesideSource = true;
                    if (state.ReserveStreamedRewrite != null && state.CommitStreamedRewrite != null)
                    {
                        string mountPoint = "../../../";
                        int targetVersion = 11;
                        ulong pathHashSeed = 0x9B56FB58ul;
                        var allPatchedByPath = new Dictionary<string, UnrealPakPatchFile>(StringComparer.OrdinalIgnoreCase);
                        foreach (var (sourcePakPath, pakReplacements) in group)
                        {
                            var (mp, ver, seed, patched, _, _) = UnrealPakFormat.BuildPatchedLocresEntries(
                                sourcePakPath, pakReplacements, db.DisplayFont, cancellation, source.UnrealAesKey,
                                targetLocaleCode: HasTargetSlot ? TargetLocale : null, displayGroups: db.Groups, diagnostic: db.Diagnostic);
                            VerifyDiagnosticPakDelivery(pakReplacements, patched);
                            if (patched.Count > 0)
                            {
                                mountPoint = mp;
                                targetVersion = ver;
                                if (seed != 0) pathHashSeed = seed;
                                foreach (var pf in patched)
                                {
                                    if (db.Diagnostic != null && HasTargetSlot
                                        && pf.RelativePath.EndsWith(".locres", StringComparison.OrdinalIgnoreCase)
                                        && allPatchedByPath.ContainsKey(pf.RelativePath))
                                        throw DiagnosticSlotUnavailable(TargetLocale);
                                    allPatchedByPath[pf.RelativePath] = pf;
                                }
                            }
                        }
                        if (allPatchedByPath.Count == 0) continue;

                        var dummyEntry = new ResourceEntry(patchRelPath, 0, (_, _) => { });
                        string stagedPath = state.ReserveStreamedRewrite(dummyEntry);
                        UnrealPakCodec.WritePatchPak(stagedPath, mountPoint, [.. allPatchedByPath.Values], targetVersion, cancellation, pathHashSeed);
                        string afterPatchHash = PackageInstaller.FileHash(stagedPath, cancellation);
                        state.ExpectedHashes[patchRelPath] = afterPatchHash;
                        state.Changes.Add(new(patchRelPath, "", afterPatchHash));
                        state.CommitStreamedRewrite(dummyEntry, stagedPath);
                    }
                    else
                    {
                        state.Changes.Add(new(patchRelPath, "", "pending"));
                    }
                    if (HasTargetSlot) state.TargetSlotApplied = true;
                    unrealPatchGenerated = true;
                }
                if (unrealPatchGenerated)
                {
                    string names = string.Join("، ", patchFileNames.Distinct(StringComparer.OrdinalIgnoreCase));
                    string sigHint = anySigBesideSource
                        ? " (ملاحظة: إذا كانت اللعبة تتحقق من توقيع .sig فقد تحتاج نسخ ملف .sig المجاور باسم حزمة التعديل)."
                        : "";
                    string displaySummary = db.UnrealDisplay.DescribeArabicSummary();
                    string displaySuffix = displaySummary.Length > 0 ? $" · العرض العربي: {displaySummary}" : "";
                    string ueNote = $"تم توليد حزمة تعديل Unreal جاهزة ({names}) مع حقن الخط العربي الثنائي ({unrealFont.DisplayName}) داخل Content/Paks/ دون تعديل ملفات اللعبة الأصلية.{sigHint}{displaySuffix}";
                    state.AppendNotice(ueNote);
                }
            }
            if (state.UnrealIoStorePatched)
            {
                var unrealFont = ArabicFontCatalog.ResolveForUnreal(db.DisplayFont).Choice;
                string displaySummary = db.UnrealDisplay.DescribeArabicSummary();
                string displaySuffix = displaySummary.Length > 0 ? $" · العرض العربي: {displaySummary}" : "";
                string ioNote = $"تم تحديث حزمة Unreal Engine 5 (IoStore .pak) بالتدفّق المباشر مع حقن الخط العربي الثنائي ({unrealFont.DisplayName}) وحفظ نسخة احتياطية كاملة للاستعادة بضغطة زر.{displaySuffix}";
                state.AppendNotice(ioNote);
            }
        }

        public void ApplyUnityPostPass()
        {
            ApplyAddressablesCatalog();
            ApplyStandaloneTmpHost();
            ApplyLooseUnityFontsAndDisplayNotice();
            ApplyClassicRtlPlugin();
        }

        private void ApplyAddressablesCatalog()
        {
            if (!source.IsArchive && state.BundleUpdates.Count > 0)
            {
                var catalogPatches = UnityAddressablesCatalog.PreparePatches(source.Root, state.BundleUpdates, cancellation);
                foreach (var patch in catalogPatches)
                {
                    string afterHash = Identity.Hash(patch.RewrittenBytes);
                    state.ExpectedHashes[patch.RelativePath] = afterHash;
                    state.Changes.Add(new(patch.RelativePath, patch.OriginalHash, afterHash));
                    var catalogEntry = index.Entries.FirstOrDefault(e => e.Path == patch.RelativePath)
                        ?? ResourceEntry.FromBytes(patch.RelativePath, patch.RewrittenBytes);
                    state.StageChange?.Invoke(catalogEntry, patch.RewrittenBytes);
                }
                if (catalogPatches.Count > 0 && state.Notice.Length == 0)
                {
                    string catalogNames = string.Join(", ", catalogPatches.Select(p => Path.GetFileName(p.RelativePath)));
                    state.Notice = $"تم تحديث حزم Unity Localization ومزامنة فهرس Addressables ({catalogNames}) تلقائياً.";
                }
            }
        }

        private void ApplyStandaloneTmpHost()
        {
            if (source.IsArchive || !state.AnyNonI2UnityArabic || state.UnityTmpPatchedInResource || standaloneUnityTmpHost == null)
                return;

            var settingsEntry = standaloneUnityTmpHost.SettingsEntry;
            var fontEntry = standaloneUnityTmpHost.FontEntry;
            if (fontEntry == null)
            {
                if (state.HasRecordedChange(settingsEntry.Path)) return;
                string hostFullPath = Path.Combine(source.Path, settingsEntry.Path);
                string beforeHost = settingsEntry.Hash(cancellation);
                if (state.ReserveStreamedRewrite != null && state.CommitStreamedRewrite != null)
                {
                    string stagedPath = state.ReserveStreamedRewrite(settingsEntry);
                    if (UnityTmpArabicPatcher.PatchFile(hostFullPath, stagedPath, db.DisplayFont, db.UnityDisplay, cancellation))
                    {
                        string afterHost = PackageInstaller.FileHash(stagedPath, cancellation);
                        if (beforeHost != afterHost)
                        {
                            state.ExpectedHashes[settingsEntry.Path] = afterHost;
                            state.Changes.Add(new(settingsEntry.Path, beforeHost, afterHost));
                            state.CommitStreamedRewrite(settingsEntry, stagedPath);
                            state.UnityTmpStandalonePatched = true;
                        }
                    }
                }
                else
                {
                    state.Changes.Add(new(settingsEntry.Path, beforeHost, beforeHost + ":pending"));
                    state.UnityTmpStandalonePatched = true;
                }
                return;
            }

            if (state.HasRecordedChange(settingsEntry.Path) || state.HasRecordedChange(fontEntry.Path))
                return;

            string settingsFullPath = Path.Combine(source.Path, settingsEntry.Path);
            string fontFullPath = Path.Combine(source.Path, fontEntry.Path);
            string beforeSettings = settingsEntry.Hash(cancellation);
            string beforeFont = fontEntry.Hash(cancellation);
            if (state.ReserveStreamedRewrite != null && state.CommitStreamedRewrite != null)
            {
                string stagedSettings = state.ReserveStreamedRewrite(settingsEntry);
                string stagedFont = state.ReserveStreamedRewrite(fontEntry);
                if (UnityTmpArabicPatcher.PatchSplitFiles(
                    settingsFullPath, stagedSettings, fontFullPath, stagedFont,
                    standaloneUnityTmpHost.FallbackFileId, db.DisplayFont, db.UnityDisplay, cancellation))
                {
                    string afterSettings = PackageInstaller.FileHash(stagedSettings, cancellation);
                    string afterFont = PackageInstaller.FileHash(stagedFont, cancellation);
                    if (beforeSettings != afterSettings || beforeFont != afterFont)
                    {
                        if (beforeSettings != afterSettings)
                        {
                            state.ExpectedHashes[settingsEntry.Path] = afterSettings;
                            state.Changes.Add(new(settingsEntry.Path, beforeSettings, afterSettings));
                            state.CommitStreamedRewrite(settingsEntry, stagedSettings);
                        }
                        if (beforeFont != afterFont)
                        {
                            state.ExpectedHashes[fontEntry.Path] = afterFont;
                            state.Changes.Add(new(fontEntry.Path, beforeFont, afterFont));
                            state.CommitStreamedRewrite(fontEntry, stagedFont);
                        }
                        state.UnityTmpStandalonePatched = true;
                    }
                }
            }
            else
            {
                state.Changes.Add(new(settingsEntry.Path, beforeSettings, beforeSettings + ":pending"));
                state.Changes.Add(new(fontEntry.Path, beforeFont, beforeFont + ":pending"));
                state.UnityTmpStandalonePatched = true;
            }
        }

        private void ApplyLooseUnityFontsAndDisplayNotice()
        {
            var patchedLooseFontNames = new List<string>();
            ArabicFontChoice? looseFontChoice = null;
            if (!source.IsArchive && state.AnyNonI2UnityArabic && !state.UnityTmpPatchedInResource && !state.UnityTmpStandalonePatched && looseUnityFonts.Count > 0)
            {
                var choices = new Dictionary<string, (ArabicFontChoice Choice, byte[] Bytes)>();
                foreach (var fontEntry in looseUnityFonts)
                {
                    if (state.HasRecordedChange(fontEntry.Path)) continue;
                    var face = db.Groups.Resolve(fontEntry.Path, db.DisplayFont);
                    if (face == null) continue;
                    if (!choices.TryGetValue(face.Id, out var font))
                        choices[face.Id] = font = ArabicFontCatalog.ResolveBilingual(face);
                    looseFontChoice = font.Choice;
                    byte[] patchedFontBytes = db.Diagnostic?.Mark(fontEntry.Path) ?? font.Bytes;
                    string afterFontHash = Identity.Hash(patchedFontBytes);
                    string beforeFontHash = fontEntry.Hash(cancellation);
                    if (beforeFontHash == afterFontHash) continue;
                    state.ExpectedHashes[fontEntry.Path] = afterFontHash;
                    state.Changes.Add(new(fontEntry.Path, beforeFontHash, afterFontHash));
                    state.StageChange?.Invoke(fontEntry, patchedFontBytes);
                    patchedLooseFontNames.Add(Path.GetFileName(fontEntry.Path));
                    state.UnityLooseFontsPatched = true;
                }
            }
            if (state.I2ArabicUpdated)
            {
                string shapingDesc = db.UnityDisplay.ShapeArabic ? $"تشكيل العربية ({db.UnityDisplay.WrapLabel})" : "عربي منطقي (RTL أصلي)";
                string i2Note = (state.UnityTmpPatchedInResource || state.UnityTmpStandalonePatched)
                    ? $"تم تحديث I2 Localization وتجهيز العرض ({shapingDesc}) وحقن الخط الاحتياطي (TextMeshPro) · الخط: {db.DisplayFont.DisplayName} · الحجم: {db.UnityDisplay.ScaleLabel}"
                    : $"تم تحديث I2 Localization وتجهيز العرض ({shapingDesc}).";
                state.AppendNotice(i2Note);
            }
            else if (state.UnityAssetsArabicUpdated || state.UnityTmpStandalonePatched)
            {
                string shapingDesc = db.UnityDisplay.ShapeArabic ? $"تشكيل العربية ({db.UnityDisplay.WrapLabel})" : "عربي منطقي (RTL أصلي)";
                string tmpNote = (state.UnityTmpPatchedInResource || state.UnityTmpStandalonePatched)
                    ? $"تم تجهيز العرض العربي ({shapingDesc}) وحقن الخط الاحتياطي (TextMeshPro) تلقائياً · الخط: {db.DisplayFont.DisplayName} · الحجم: {db.UnityDisplay.ScaleLabel}"
                    : $"تم تحديث موارد Unity (TextAsset) بنجاح.";
                state.AppendNotice(tmpNote);
            }
            else if (state.UnityLooseFontsPatched && looseFontChoice != null)
            {
                string shapingDesc = db.UnityDisplay.ShapeArabic ? $"تشكيل العربية ({db.UnityDisplay.WrapLabel})" : "عربي منطقي (RTL أصلي)";
                string fontNote = $"تم حقن الخط العربي+اللاتيني الثنائي ({looseFontChoice.DisplayName}) في خطوط اللعبة ({string.Join("، ", patchedLooseFontNames)}) وتجهيز العرض ({shapingDesc}).";
                state.AppendNotice(fontNote);
            }
            else if (state.AnyNonI2UnityArabic)
            {
                string shapingDesc = db.UnityDisplay.ShapeArabic ? $"تشكيل العربية ({db.UnityDisplay.WrapLabel})" : "عربي منطقي (RTL أصلي)";
                string dynNote = $"تم تجهيز العرض العربي ({shapingDesc}) لخطوط Unity.";
                state.AppendNotice(dynNote);
            }
        }

        private void ApplyClassicRtlPlugin()
        {
            bool wantClassicRtlPlugin = db.IncludeClassicUnityRtlPlugin;
            if (!source.IsArchive && profile.Name == "unity" && wantClassicRtlPlugin && state.Changes.Count > 0
                && Directory.Exists(source.Path)
                && UnityClassicRtlPlugin.DetectBackend(source.Path) != UnityScriptingBackend.Il2Cpp)
            {
                byte[] pluginDll = UnityClassicRtlPlugin.LoadPluginBytes();
                byte[] pluginCfg = UnityClassicRtlPlugin.BuildDefaultConfigBytes(
                    fixPreShaped: true,
                    fixLogical: true);

                foreach (var (relPath, payload) in new[]
                {
                    (UnityClassicRtlPlugin.PluginRelativePath, pluginDll),
                    (UnityClassicRtlPlugin.ConfigRelativePath, pluginCfg)
                })
                {
                    if (state.HasRecordedChange(relPath))
                        continue;
                    string diskPath = Path.Combine(source.Path, relPath.Replace('/', Path.DirectorySeparatorChar));
                    string origHash = File.Exists(diskPath) ? PackageInstaller.FileHash(diskPath, cancellation) : "";
                    string afterHash = Identity.Hash(payload);
                    if (origHash == afterHash) continue;
                    state.ExpectedHashes[relPath] = afterHash;
                    state.Changes.Add(new(relPath, origHash, afterHash));
                    state.StageChange?.Invoke(ResourceEntry.FromBytes(relPath, payload), payload);
                    state.UnityClassicRtlPluginBundled = true;
                }

                if (state.UnityClassicRtlPluginBundled)
                {
                    string rtlNote = "تم إرفاق ملحق إصلاح التفاف الأسطر (Locara.UnityRtlFix) تلقائياً داخل مجلد BepInEx.";
                    state.AppendNotice(rtlNote);
                }
            }
        }

        private static readonly string[] CjkFontNameTokens =
            ["cjk", "jp", "ja", "ko", "kr", "zh", "sc", "tc", "cn", "hans", "hant", "notosanssc", "notosansjp", "notosanskr"];

        private static List<ResourceEntry> FindPatchableLooseUnityFonts(Source source, ResourceIndex index)
        {
            if (source.IsArchive || !Directory.Exists(source.Path)) return [];
            var all = new List<ResourceEntry>();
            foreach (var entry in index.Entries)
            {
                string norm = entry.Path.Replace('\\', '/');
                if (!norm.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase)) continue;
                if (!norm.Contains("_Data/", StringComparison.OrdinalIgnoreCase)) continue;
                if (norm.Contains("/MonoBleedingEdge/", StringComparison.OrdinalIgnoreCase)
                    || norm.Contains("/Plugins/", StringComparison.OrdinalIgnoreCase)
                    || norm.Contains("/Engine/", StringComparison.OrdinalIgnoreCase))
                    continue;
                all.Add(entry);
            }
            if (all.Count == 0) return all;
            var nonCjk = all.Where(e =>
            {
                string stem = Path.GetFileNameWithoutExtension(e.Path).ToLowerInvariant();
                return !CjkFontNameTokens.Any(tok => stem.Contains(tok, StringComparison.Ordinal));
            }).ToList();
            return nonCjk.Count > 0 ? nonCjk : all;
        }

        private static StandaloneTmpHost? FindPatchableUnityTmpHost(Source source, ResourceIndex index)
        {
            if (source.IsArchive || !Directory.Exists(source.Path)) return null;
            foreach (string targetName in new[] { "resources.assets", "data.unity3d" })
            {
                foreach (var entry in index.Entries)
                {
                    if (!Path.GetFileName(entry.Path).Equals(targetName, StringComparison.OrdinalIgnoreCase)) continue;
                    string full = Path.Combine(source.Path, entry.Path);
                    if (UnityTmpArabicPatcher.CanPatchFile(full)) return new StandaloneTmpHost(entry);
                }
            }

            foreach (var entry in index.Entries)
            {
                if (!Path.GetFileName(entry.Path).Equals("resources.assets", StringComparison.OrdinalIgnoreCase)) continue;
                string full = Path.Combine(source.Path, entry.Path);
                if (!UnityTmpArabicPatcher.TryFindSplitSibling(full, out string? siblingName, out int externalFileId)
                    || string.IsNullOrWhiteSpace(siblingName))
                    continue;

                string entryDir = (Path.GetDirectoryName(entry.Path.Replace('\\', '/')) ?? "").Replace('\\', '/');
                string expectedRel = entryDir.Length == 0 ? siblingName : $"{entryDir}/{siblingName}";
                var fontEntry = index.Entries.FirstOrDefault(e =>
                    e.Path.Replace('\\', '/').Equals(expectedRel, StringComparison.OrdinalIgnoreCase));
                if (fontEntry != null)
                    return new StandaloneTmpHost(entry, fontEntry, externalFileId);
            }
            return null;
        }

        private static ResourceEntry? FindSiblingUnityBundleEntry(
            ResourceEntry sourceEntry,
            string targetLanguageSlot,
            ResourceIndex index,
            IReadOnlyCollection<string> allIndexPaths,
            CancellationToken cancellation)
        {
            string? resolvedPath = TargetLanguageSlotService.ResolveSiblingTargetPath(
                sourceEntry.Path, targetLanguageSlot, allIndexPaths, out bool exists);
            if (exists && !string.IsNullOrWhiteSpace(resolvedPath)
                && !resolvedPath.Equals(sourceEntry.Path, StringComparison.OrdinalIgnoreCase))
            {
                var direct = index.Entries.FirstOrDefault(e => e.Path.Equals(resolvedPath, StringComparison.OrdinalIgnoreCase));
                if (direct != null) return direct;
            }

            string sourceDir = Path.GetDirectoryName(sourceEntry.Path.Replace('\\', '/')) ?? "";
            var candidates = index.Entries
                .Where(e => e.Path.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase)
                    && !e.Path.Equals(sourceEntry.Path, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(e => string.Equals(
                    Path.GetDirectoryName(e.Path.Replace('\\', '/')) ?? "",
                    sourceDir,
                    StringComparison.OrdinalIgnoreCase));

            foreach (var cand in candidates)
            {
                cancellation.ThrowIfCancellationRequested();
                if (cand.Size is <= 32 or > 32L * 1024 * 1024) continue;
                try
                {
                    byte[] bytes = cand.Read(cancellation);
                    string? locale = UnityBundleFormat.DetectStringTableLocale(bytes);
                    if (!string.IsNullOrWhiteSpace(locale)
                        && TargetLanguageSlotService.LocalesMatch(locale, targetLanguageSlot))
                    {
                        return cand;
                    }
                }
                catch
                {
                    // Skip unreadable bundles
                }
            }

            return null;
        }
    }
}
