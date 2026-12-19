using System.Text.Json;

namespace Locara.Core;

public enum PlayerAddressMode
{
    MasculineDefault = 0,
    Feminine = 1,
    Neutral = 2
}

/// <summary>
/// Strongly-typed settings and metadata accessor over <see cref="ProjectStore"/>,
/// eliminating scattered string-literal setting keys across services and UI handlers.
/// </summary>
public sealed class ProjectSettings(ProjectStore store)
{
    public const string GettextPoTargetKey = "gettext_po_target";
    public const string UnrealAesKeySetting = "unreal_aes_key";
    public const string ContentCategoriesKey = "content_categories";
    public const string TargetLanguageSlotKey = "target_language_slot";
    public const string WorldBriefKey = "world_brief";
    public const string PlayerAddressModeKey = "player_address_mode";

    public string Name
    {
        get => store.Get("name");
        set => store.Set("name", value);
    }

    public string Source
    {
        get => store.Get("source");
        set => store.Set("source", value);
    }

    public string Engine
    {
        get => store.Get("engine");
        set => store.Set("engine", value);
    }

    public string SourceScope => store.Get("source_scope");

    public string ScanVersion
    {
        get => store.Get("scan_version");
        set => store.Set("scan_version", value);
    }

    public void TouchScanVersion() => ScanVersion = Guid.NewGuid().ToString("N");

    public string ScannedSource
    {
        get => store.Get("scanned_source");
        set => store.Set("scanned_source", value);
    }

    public string ScannedEngine
    {
        get => store.Get("scanned_engine");
        set => store.Set("scanned_engine", value);
    }

    public string ScannedPackage
    {
        get => store.Get("scanned_package");
        set => store.Set("scanned_package", value);
    }

    public string ExtractionRevision
    {
        get => store.Get("extraction_revision");
        set => store.Set("extraction_revision", value);
    }

    public string DisplayFont
    {
        get => store.Get("display_font");
        set => store.Set("display_font", value);
    }

    public string GettextPoTarget
    {
        get => store.Get(GettextPoTargetKey).Trim();
        set => store.Set(GettextPoTargetKey, (value ?? "").Trim());
    }

    // Desktop opens a new connection for each operation. Never serialize session credentials.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> SessionKeys =
        new(StringComparer.OrdinalIgnoreCase);
    private string SessionId => Path.TrimEndingDirectorySeparator(store.DirectoryPath) + "|" + SourceScope;
    private string StoredKeyName => UnrealAesKeySetting + ":" + SourceScope;
    private string SavedKey => store.Get(StoredKeyName) is { Length: > 0 } key
        ? key : store.Get(UnrealAesKeySetting).Trim();

    public bool HasSavedUnrealAesKey => SavedKey.Length > 0;

    public string UnrealAesKey
    {
        get => SessionKeys.TryGetValue(SessionId, out var key) ? key : SavedKey;
        set
        {
            string key = (value ?? "").Trim();
            // A savepoint also works when migrating a legacy key inside ChangeSource.
            store.Execute("SAVEPOINT save_unreal_key");
            try
            {
                store.Set(StoredKeyName, key);
                store.Execute("DELETE FROM settings WHERE key=$legacy", ("$legacy", UnrealAesKeySetting));
                store.Execute("RELEASE save_unreal_key");
            }
            catch
            {
                store.Execute("ROLLBACK TO save_unreal_key; RELEASE save_unreal_key");
                throw;
            }
            SessionKeys.TryRemove(SessionId, out _);
        }
    }

    public void SetUnrealAesKeyForSession(string value)
    {
        string key = value.Trim();
        if (key.Length == 0) SessionKeys.TryRemove(SessionId, out _);
        else SessionKeys[SessionId] = key;
    }

    public static void ForgetSessionKeys(string projectPath)
    {
        string prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectPath)) + "|";
        foreach (string key in SessionKeys.Keys)
            if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                SessionKeys.TryRemove(key, out _);
    }

    public ContentCategory SelectedContentCategories
    {
        get => ContentCategoryClassifier.ParseMask(store.Get(ContentCategoriesKey));
        set
        {
            ContentCategory effective = value & ContentCategory.All;
            store.Set(ContentCategoriesKey, ContentCategoryClassifier.SerializeMask(effective == ContentCategory.None ? ContentCategory.All : effective));
        }
    }

    public string TargetLanguageSlot
    {
        get => store.Get(TargetLanguageSlotKey).Trim();
        set => store.Set(TargetLanguageSlotKey, (value ?? "").Trim());
    }

    public string WorldBrief
    {
        get => store.Get(WorldBriefKey).Trim();
        set => store.Set(WorldBriefKey, (value ?? "").Trim());
    }

    public PlayerAddressMode PlayerAddress
    {
        get => store.Get(PlayerAddressModeKey).Trim().ToLowerInvariant() switch
        {
            "feminine" => PlayerAddressMode.Feminine,
            "neutral" => PlayerAddressMode.Neutral,
            _ => PlayerAddressMode.MasculineDefault
        };
        set => store.Set(PlayerAddressModeKey, value switch
        {
            PlayerAddressMode.Feminine => "feminine",
            PlayerAddressMode.Neutral => "neutral",
            _ => "masculine"
        });
    }

    public static string DescribePlayerAddressRule(PlayerAddressMode mode) => mode switch
    {
        PlayerAddressMode.Feminine =>
            "عند مخاطبة اللاعب مباشرة بدون قرينة جنس في النص (You)، اعتمد صيغة المفرد المؤنث (أنتِ) كافتراضي موحّد، مع الالتزام الصارم بجنس شخصيات القصة الأخرى، واستخدم صيغة المصدر لأزرار وعناوين الواجهة.",
        PlayerAddressMode.Neutral =>
            "عند مخاطبة اللاعب مباشرة بدون قرينة جنس في النص (You)، فضّل الصياغات المحايدة أو صيغة الجمع اللطيفة متى استقام المعنى، مع استخدام صيغة المصدر لأزرار وعناوين الواجهة.",
        _ =>
            "عند مخاطبة اللاعب مباشرة بدون قرينة جنس في النص (You)، اعتمد صيغة المفرد المذكر (أنتَ) كافتراضي موحّد، مع الالتزام الصارم بالتأنيث أو التذكير لشخصيات القصة المعروف جنسها، واستخدم صيغة المصدر لأزرار وعناوين الواجهة (مثل: حفظ، تحميل، خروج) لا صيغة الأمر."
    };

    public static bool IsValidUnrealAesKey(string? raw) =>
        UnrealPakCodec.TryParseAesKey(raw, out _);

    public byte[]? ResolveUnrealAesKeyBytes() =>
        UnrealPakCodec.TryParseAesKey(UnrealAesKey, out byte[]? keyBytes) ? keyBytes : null;

    public bool AutomaticOutput
    {
        get => store.Get("automatic_output") == "true";
        set => store.Set("automatic_output", value ? "true" : "false");
    }

    public bool UseSharedMemoryPrefill
    {
        get
        {
            string raw = store.Get("use_shared_memory_prefill");
            return raw.Length == 0 || raw == "true" || raw == "1";
        }
        set => store.Set("use_shared_memory_prefill", value ? "true" : "false");
    }

    public bool IncludeClassicUnityRtlPlugin
    {
        get
        {
            string raw = store.Get("unity_classic_rtl_plugin");
            return raw == "true" || raw == "1";
        }
        set => store.Set("unity_classic_rtl_plugin", value ? "true" : "false");
    }

    /// <summary>
    /// GameMaker <c>data.win</c> optional build-time Arabic pre-shaping. Default <c>false</c>: logical UTF-8 text.
    /// </summary>
    public bool GameMakerShapeArabic
    {
        get
        {
            string raw = store.Get("gamemaker_shape_arabic");
            return raw == "true" || raw == "1";
        }
        set => store.Set("gamemaker_shape_arabic", value ? "true" : "false");
    }

    public UnityArabicDisplayOptions ResolveUnityDisplayOptions() =>
        UnityArabicDisplayOptions.Parse(
            store.Get("unity_arabic_wrap"),
            store.Get("unity_arabic_font_scale"),
            store.Get("unity_arabic_shaping"),
            store.Get("unity_arabic_contrast"));

    public void SaveUnityDisplayOptions(UnityArabicDisplayOptions options)
    {
        store.Set("unity_arabic_wrap", options.WrapMode);
        store.Set("unity_arabic_font_scale", options.FontScale.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
        store.Set("unity_arabic_shaping", options.ShapeArabic ? "1" : "0");
        store.Set("unity_arabic_contrast", options.ContrastBoost ? "1" : "0");
    }

    public UnrealArabicDisplayOptions ResolveUnrealDisplayOptions()
    {
        var options = UnrealArabicDisplayOptions.Parse(
            store.Get("unreal_arabic_mode"), store.Get("unreal_arabic_ltr_ui_anchor") == "1");
        if (!HasCurrentUnrealScan) return options;

        options = options with { AutoDetect = store.Get(UnrealDetectionKey) == "1" };
        var entries = UnrealDisplayGroups.Read(store.Get(UnrealDisplayModesKey));
        if (entries.Count == 0) return options;

        var activeEntries = store.Query("""
            SELECT u.id
            FROM json_each($ids) AS selected
            CROSS JOIN units AS u ON u.id = selected.value
            WHERE u.active=1
            """, row => row.GetString(0), ("$ids", JsonSerializer.Serialize(entries.Keys)))
            .ToDictionary(id => id, id => entries[id], StringComparer.Ordinal);
        return activeEntries.Count == 0 ? options : options with { Overrides = new UnrealDisplayGroups(activeEntries) };
    }

    public void SetUnrealDisplayModes(IEnumerable<string> unitIds, UnrealDisplayMode mode, string? expectedScanVersion = null)
    {
        ArgumentNullException.ThrowIfNull(unitIds);
        if (!Enum.IsDefined(mode))
            throw new ArgumentOutOfRangeException(nameof(mode));
        var ids = unitIds.ToHashSet(StringComparer.Ordinal);
        if (ids.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Unit IDs must be nonempty.", nameof(unitIds));
        if (ids.Count == 0) return;

        store.Execute("BEGIN IMMEDIATE");
        try
        {
            if (!HasCurrentUnrealScan)
                throw new InvalidOperationException("يلزم فحص مصدر Unreal الحالي لتعديل طريقة عرض النصوص.");
            if ((expectedScanVersion is not null && expectedScanVersion != ScanVersion)
                || store.CountUnitsByIds(ids) != ids.Count)
                throw new InvalidOperationException("تغيّرت النصوص النشطة. حدّث المجموعة وحاول مجددًا.");

            string key = UnrealDisplayModesKey;
            var entries = UnrealDisplayGroups.Read(store.Get(key));
            foreach (string id in ids)
            {
                if (mode == UnrealDisplayMode.Inherit)
                    entries.Remove(id);
                else
                    entries[id] = mode;
            }

            if (entries.Count == 0)
                store.Execute("DELETE FROM settings WHERE key=$key", ("$key", key));
            else
                store.Set(key, JsonSerializer.Serialize(entries));
            store.Execute("COMMIT");
        }
        catch
        {
            store.Execute("ROLLBACK");
            throw;
        }
    }

    private bool HasCurrentUnrealScan =>
        ScannedEngine == "unreal" && ScannedSource is { Length: > 0 } source && source == Source && SourceScope.Length > 0;

    private string UnrealDisplayModesKey => "unreal_display_modes:" + UnrealDisplayScope;
    private string UnrealDetectionKey => "unreal_auto_detect:" + UnrealDisplayScope;
    private string UnrealDisplayScope =>
        Identity.Hash(JsonSerializer.SerializeToUtf8Bytes(new[] { SourceScope, ScannedPackage }));

    public void SaveUnrealDisplayOptions(UnrealArabicDisplayOptions options)
    {
        string detectionKey = HasCurrentUnrealScan ? UnrealDetectionKey : "";
        if (options.AutoDetect && detectionKey.Length == 0)
            throw new InvalidOperationException("يلزم فحص مصدر Unreal الحالي لتعديل طريقة عرض النصوص.");
        store.Execute("""
            INSERT INTO settings(key,value)
            SELECT 'unreal_arabic_mode',$mode UNION ALL SELECT 'unreal_arabic_ltr_ui_anchor',$anchor
            UNION ALL SELECT $key,$enabled WHERE $key<>''
            ON CONFLICT(key) DO UPDATE SET value=excluded.value
            """, ("$mode", options.Mode), ("$anchor", options.AnchorUiLeft ? "1" : "0"),
            ("$key", detectionKey), ("$enabled", options.AutoDetect ? "1" : "0"));
    }

    public string RenpySdk
    {
        get => store.Get("renpy_sdk");
        set => store.Set("renpy_sdk", value ?? "");
    }

    public string GetRenpyOriginFor(string source) => store.Get("renpy-origin-for:" + source);

    public string EditorViewKey => "editor-view:" + SourceScope + ":" + ScannedPackage;

    public string GetEditorViewRaw() => store.Get(EditorViewKey);

    public void SetEditorViewRaw(string serialized) => store.Set(EditorViewKey, serialized);

    public ArabicFontChoice ResolveDisplayFont(string? customFontsDir = null) =>
        ArabicFontCatalog.Resolve(DisplayFont, customFontsDir ?? Path.Combine(LocaraPaths.UserDataDirectory, "fonts"));

    public List<Diagnostic> ReadScanErrors()
    {
        string raw = store.Get("scan_errors");
        if (string.IsNullOrWhiteSpace(raw) || raw == "[]") return [];
        try { return JsonSerializer.Deserialize<List<Diagnostic>>(raw) ?? []; }
        catch (JsonException) { return [new Diagnostic("", raw)]; }
    }

    public void WriteScanErrors(IReadOnlyList<Diagnostic> errors) =>
        store.Set("scan_errors", JsonSerializer.Serialize(errors));

    public List<Diagnostic> ReadScanAdvisories()
    {
        string raw = store.Get("scan_advisories");
        if (string.IsNullOrWhiteSpace(raw) || raw == "[]") return [];
        try { return JsonSerializer.Deserialize<List<Diagnostic>>(raw) ?? []; }
        catch (JsonException) { return []; }
    }

    public void WriteScanAdvisories(IReadOnlyList<Diagnostic> advisories) =>
        store.Set("scan_advisories", JsonSerializer.Serialize(advisories));

    private string PackageSettingKey => "package:" + SourceScope;
    private string PackageSpellingKey(string package) => "package-spelling:" + SourceScope + ":" + package.ToUpperInvariant();
    private string RulesKey(string resource) => "extraction:" + SourceScope + ":" + resource;
    private string FileSelectionKey(string package) => "file-selection:" + SourceScope + ":" + package;
    private string FileSelectionModeKey(string package) => "file-selection-mode:" + SourceScope + ":" + package;

    public string SelectedPackageRaw
    {
        get => store.Get(PackageSettingKey);
        set => store.Set(PackageSettingKey, value);
    }

    public string GetPackageSpelling(string package) => store.Get(PackageSpellingKey(package));
    public void SetPackageSpelling(string package, string spelling) => store.Set(PackageSpellingKey(package), spelling);

    public ExtractionRule? GetExtractionRule(string resource)
    {
        string raw = store.Get(RulesKey(resource));
        return raw.Length == 0 ? null : JsonSerializer.Deserialize<ExtractionRule>(raw);
    }

    public string GetExtractionRuleRaw(string resource) => store.Get(RulesKey(resource));

    public void SetExtractionRuleRaw(string resource, string serialized) => store.Set(RulesKey(resource), serialized);

    public Dictionary<string, bool> LoadFileSelection(string package)
    {
        string raw = store.Get(FileSelectionKey(package));
        if (raw.Length == 0) return new(StringComparer.Ordinal);
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, bool>>(raw) is { } parsed
                ? new(parsed, StringComparer.Ordinal)
                : new(StringComparer.Ordinal);
        }
        catch (JsonException) { return new(StringComparer.Ordinal); }
    }

    public void SaveFileSelection(string package, Dictionary<string, bool> selection) =>
        store.Set(FileSelectionKey(package), JsonSerializer.Serialize(selection));

    public Dictionary<string, string> LoadFileSelectionModes(string package)
    {
        string raw = store.Get(FileSelectionModeKey(package));
        if (raw.Length == 0) return new(StringComparer.Ordinal);
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(raw) is { } parsed
                ? new(parsed, StringComparer.Ordinal)
                : new(StringComparer.Ordinal);
        }
        catch (JsonException) { return new(StringComparer.Ordinal); }
    }

    public void SaveFileSelectionModes(string package, Dictionary<string, string> modes) =>
        store.Set(FileSelectionModeKey(package), JsonSerializer.Serialize(modes));
}
