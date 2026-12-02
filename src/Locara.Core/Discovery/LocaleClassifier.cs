using System.Globalization;

namespace Locara.Core;

/// <summary>
/// Central locale &amp; localization-directory intelligence used across resource discovery,
/// secondary-language lazy skipping, Gettext template detection, and file catalog classification.
/// </summary>
internal static class LocaleClassifier
{
    private static readonly HashSet<string> AmbiguousShortLocaleTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "id", "no", "it", "he", "hi"
    };

    private static readonly HashSet<string> ExplicitLocalizationDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "localization", "localisation", "localization files", "localisation files",
        "locales", "locale", "lang", "language", "languages", "language files",
        "translations", "translation", "i18n", "l10n", "dialogues", "dialogs", "subtitles", "captions", "tl"
    };

    private static readonly HashSet<string> LocalizationContextFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "localization", "localisation", "localization files", "localisation files",
        "locales", "locale", "lang", "language", "languages", "language files",
        "translations", "translation", "i18n", "l10n", "strings", "dialogues", "dialogs", "subtitles", "captions", "tl", "text"
    };

    private static readonly string[] LocalizationFileStems =
    [
        "strings_", "strings-", "locale_", "locale-", "lang_", "lang-",
        "loc_", "loc-", "i18n_", "i18n-", "l10n_", "l10n-", "subtitles_", "dialogue_", "dialog_"
    ];

    private static readonly HashSet<string> DedicatedLocalizationExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".po", ".pot", ".locres", ".translation", ".xlf", ".xliff", ".strings"
    };

    private static readonly HashSet<string> KnownLocaleCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "en", "eng", "english", "englishus", "englishuk", "en-us", "en-gb", "en_us", "en_gb",
        "de", "deu", "ger", "german", "de-de", "de_de",
        "fr", "fra", "fre", "french", "fr-fr", "fr_fr",
        "es", "esp", "spa", "spanish", "spanishlatam", "latinspanish", "es-es", "es-419", "es-mx", "es_es", "es_419", "es_mx",
        "it", "ita", "italian", "it-it", "it_it",
        "ja", "jpn", "jp", "jap", "japanese", "ja-jp", "ja_jp",
        "ko", "kor", "kr", "korean", "ko-kr", "ko_kr",
        "pt", "por", "ptb", "pt-br", "pt-pt", "pt_br", "pt_pt", "portuguese", "brazilianportuguese", "brazportuguese",
        "ru", "rus", "russian", "ru-ru", "ru_ru",
        "zh", "zho", "zhs", "zht", "chs", "cht", "zh-cn", "zh-tw", "zh_cn", "zh_tw", "zh-hans", "zh-hant", "zh_hans", "zh_hant",
        "chinese", "chinesesimplified", "chinesetraditional", "chinesehongkong", "simplifiedchinese", "traditionalchinese",
        "pl", "pol", "polish", "tr", "tur", "turkish", "th", "tha", "thai",
        "nl", "nld", "dutch", "sv", "swe", "swedish", "da", "dan", "danish",
        "fi", "fin", "finn", "finnish", "no", "nor", "nb", "norwegian",
        "cs", "ces", "cze", "czech", "hu", "hun", "hungarian", "ro", "ron", "romanian",
        "uk", "ukr", "ukrainian", "vi", "vie", "vietnamese", "id", "ind", "indonesian",
        "ar", "ara", "arabic", "he", "heb", "hebrew", "el", "ell", "greek", "hi", "hin", "bg", "bul"
    };

    public static string StripContainerPrefix(string resourcePath)
    {
        int bar = resourcePath.LastIndexOf(" | ", StringComparison.Ordinal);
        return (bar >= 0 ? resourcePath[(bar + 3)..] : resourcePath).Replace('\\', '/');
    }

    public static bool IsKnownLocaleToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;
        if (KnownLocaleCodes.Contains(token)) return true;
        int sep = token.IndexOfAny(['_', '-']);
        if (sep is 2 or 3 && token.LastIndexOfAny(['_', '-']) == sep)
        {
            string lang = token[..sep];
            string region = token[(sep + 1)..];
            if (KnownLocaleCodes.Contains(lang) && region.Length is >= 2 and <= 4 && region.All(char.IsLetterOrDigit))
                return true;
        }
        return false;
    }

    public static bool IsExplicitLocalizationDirectory(string resourcePath)
    {
        string[] parts = StripContainerPrefix(resourcePath).Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length - 1; i++)
        {
            if (ExplicitLocalizationDirectories.Contains(parts[i]))
                return true;
        }
        return false;
    }

    public static bool IsLocalizationContextPath(string normalizedInnerPath)
    {
        string[] parts = normalizedInnerPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length - 1; i++)
        {
            if (LocalizationContextFolders.Contains(parts[i]))
                return true;
        }
        string fileName = parts.Length > 0 ? parts[^1] : "";
        foreach (string stem in LocalizationFileStems)
        {
            if (fileName.StartsWith(stem, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static bool IsEnglishLocaleCode(string? code) =>
        !string.IsNullOrWhiteSpace(code)
        && (code.Equals("en", StringComparison.OrdinalIgnoreCase)
            || code.Equals("eng", StringComparison.OrdinalIgnoreCase)
            || code.Equals("english", StringComparison.OrdinalIgnoreCase)
            || code.Equals("englishus", StringComparison.OrdinalIgnoreCase)
            || code.Equals("englishuk", StringComparison.OrdinalIgnoreCase)
            || code.StartsWith("en-", StringComparison.OrdinalIgnoreCase)
            || code.StartsWith("en_", StringComparison.OrdinalIgnoreCase));

    public static bool IsGettextTemplate(string resourcePath)
    {
        string p = StripContainerPrefix(resourcePath);
        if (!Path.GetExtension(p).Equals(".pot", StringComparison.OrdinalIgnoreCase))
            return false;
        string? locale = ExtractPathLocale(resourcePath);
        return locale == null || IsEnglishLocaleCode(locale);
    }

    public static bool IsPrimaryLocaleSource(string resourcePath) =>
        IsEnglishLocaleCode(ExtractPathLocale(resourcePath)) || IsGettextTemplate(resourcePath);

    public static bool IsDedicatedLocalizationResource(string resourcePath, string formatName)
    {
        if (LocalizationProviderRegistry.TryGetByName(formatName, out var provider) && provider.Metadata.IsDedicatedLocalization)
            return true;
        if (formatName == "xml/xliff")
        {
            string ext = Path.GetExtension(StripContainerPrefix(resourcePath));
            if (ext.Equals(".xlf", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".xliff", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return IsExplicitLocalizationDirectory(resourcePath) && IsPrimaryLocaleSource(resourcePath);
    }

    public static string? ExtractPathLocale(string resourcePath)
    {
        string p = StripContainerPrefix(resourcePath);
        string[] parts = p.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length - 1; i++)
        {
            string seg = parts[i];
            if (IsKnownLocaleToken(seg))
                return seg;
        }
        string fileNoExt = Path.GetFileNameWithoutExtension(p);
        if (IsKnownLocaleToken(fileNoExt))
            return fileNoExt;

        int dot = fileNoExt.LastIndexOf('.');
        if (dot >= 0 && dot + 1 < fileNoExt.Length)
        {
            string suffix = fileNoExt[(dot + 1)..];
            if (IsKnownLocaleToken(suffix))
                return suffix;
        }

        string[] tokens = fileNoExt.Split(['_', '-', '.'], StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length >= 2)
        {
            for (int i = tokens.Length - 2; i >= 0; i--)
            {
                string pair = tokens[i] + "_" + tokens[i + 1];
                if (IsKnownLocaleToken(pair))
                    return pair;
            }

            string ext = Path.GetExtension(p);
            bool dedicatedExt = DedicatedLocalizationExtensions.Contains(ext);
            bool inLocContext = dedicatedExt || IsLocalizationContextPath(p);
            for (int i = tokens.Length - 1; i >= 0; i--)
            {
                string tok = tokens[i];
                if (!KnownLocaleCodes.Contains(tok)) continue;
                if (tok.Length >= 5)
                    return tok;
                if (!inLocContext) continue;
                if (tok.Length >= 3)
                    return tok;
                if (!AmbiguousShortLocaleTokens.Contains(tok))
                    return tok;
                if (dedicatedExt && i == tokens.Length - 1)
                    return tok;
            }
        }
        return null;
    }

    private static readonly char[] PathTokenSeparators = ['_', '-', '.'];
    private static readonly char[] LocaleSubtagSeparators = ['_', '-'];

    private static readonly Dictionary<string, string> LocaleAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = "en",
        ["eng"] = "en",
        ["english"] = "en",
        ["englishus"] = "en-us",
        ["english-us"] = "en-us",
        ["englishuk"] = "en-gb",
        ["english-uk"] = "en-gb",

        ["de"] = "de",
        ["deu"] = "de",
        ["ger"] = "de",
        ["german"] = "de",

        ["fr"] = "fr",
        ["fra"] = "fr",
        ["fre"] = "fr",
        ["french"] = "fr",

        ["es"] = "es",
        ["spa"] = "es",
        ["esp"] = "es",
        ["spanish"] = "es",
        ["spanishlatam"] = "es-419",
        ["latinspanish"] = "es-419",
        ["latinamericanspanish"] = "es-419",
        ["spanish-latam"] = "es-419",

        ["it"] = "it",
        ["ita"] = "it",
        ["italian"] = "it",

        ["ja"] = "ja",
        ["jpn"] = "ja",
        ["jp"] = "ja",
        ["jap"] = "ja",
        ["japanese"] = "ja",

        ["ko"] = "ko",
        ["kor"] = "ko",
        ["kr"] = "ko",
        ["korean"] = "ko",

        ["pt"] = "pt",
        ["por"] = "pt",
        ["portuguese"] = "pt",
        ["ptb"] = "pt-br",
        ["brazilianportuguese"] = "pt-br",
        ["brazportuguese"] = "pt-br",
        ["portuguesebrazil"] = "pt-br",
        ["portuguese-brazil"] = "pt-br",

        ["ru"] = "ru",
        ["rus"] = "ru",
        ["russian"] = "ru",

        ["zh"] = "zh",
        ["zho"] = "zh",
        ["chi"] = "zh",
        ["chinese"] = "zh",
        ["chs"] = "zh-hans",
        ["zhs"] = "zh-hans",
        ["zh-cn"] = "zh-hans",
        ["zh-sg"] = "zh-hans",
        ["zh-hans"] = "zh-hans",
        ["zh-hans-cn"] = "zh-hans",
        ["zh-hans-sg"] = "zh-hans",
        ["chinesesimplified"] = "zh-hans",
        ["simplifiedchinese"] = "zh-hans",
        ["chinese-simplified"] = "zh-hans",
        ["cht"] = "zh-hant",
        ["zht"] = "zh-hant",
        ["zh-tw"] = "zh-hant",
        ["zh-hk"] = "zh-hant",
        ["zh-mo"] = "zh-hant",
        ["zh-hant"] = "zh-hant",
        ["zh-hant-tw"] = "zh-hant",
        ["zh-hant-hk"] = "zh-hant",
        ["chinesetraditional"] = "zh-hant",
        ["traditionalchinese"] = "zh-hant",
        ["chinesehongkong"] = "zh-hant",
        ["chinese-traditional"] = "zh-hant",

        ["pl"] = "pl",
        ["pol"] = "pl",
        ["polish"] = "pl",

        ["tr"] = "tr",
        ["tur"] = "tr",
        ["turkish"] = "tr",

        ["th"] = "th",
        ["tha"] = "th",
        ["thai"] = "th",

        ["nl"] = "nl",
        ["nld"] = "nl",
        ["dut"] = "nl",
        ["dutch"] = "nl",

        ["sv"] = "sv",
        ["swe"] = "sv",
        ["swedish"] = "sv",

        ["da"] = "da",
        ["dan"] = "da",
        ["danish"] = "da",

        ["fi"] = "fi",
        ["fin"] = "fi",
        ["finn"] = "fi",
        ["finnish"] = "fi",

        ["no"] = "no",
        ["nor"] = "no",
        ["norwegian"] = "no",
        ["nb"] = "nb",

        ["cs"] = "cs",
        ["ces"] = "cs",
        ["cze"] = "cs",
        ["czech"] = "cs",

        ["hu"] = "hu",
        ["hun"] = "hu",
        ["hungarian"] = "hu",

        ["ro"] = "ro",
        ["ron"] = "ro",
        ["rum"] = "ro",
        ["romanian"] = "ro",

        ["uk"] = "uk",
        ["ukr"] = "uk",
        ["ukrainian"] = "uk",

        ["vi"] = "vi",
        ["vie"] = "vi",
        ["vietnamese"] = "vi",

        ["id"] = "id",
        ["ind"] = "id",
        ["indonesian"] = "id",

        ["ar"] = "ar",
        ["ara"] = "ar",
        ["arabic"] = "ar",

        ["he"] = "he",
        ["heb"] = "he",
        ["iw"] = "he",
        ["hebrew"] = "he",

        ["el"] = "el",
        ["ell"] = "el",
        ["gre"] = "el",
        ["greek"] = "el",

        ["hi"] = "hi",
        ["hin"] = "hi",
        ["hindi"] = "hi",

        ["bg"] = "bg",
        ["bul"] = "bg",
        ["bulgarian"] = "bg"
    };

    private static readonly Dictionary<string, (string Arabic, string Native)> DisplayNames = new(StringComparer.Ordinal)
    {
        ["en"] = ("الإنجليزية", "English"),
        ["de"] = ("الألمانية", "Deutsch"),
        ["ru"] = ("الروسية", "Русский"),
        ["fr"] = ("الفرنسية", "Français"),
        ["es"] = ("الإسبانية", "Español"),
        ["es-419"] = ("الإسبانية اللاتينية", "Español"),
        ["it"] = ("الإيطالية", "Italiano"),
        ["pl"] = ("البولندية", "Polski"),
        ["tr"] = ("التركية", "Türkçe"),
        ["ja"] = ("اليابانية", "日本語"),
        ["ko"] = ("الكورية", "한국어"),
        ["zh"] = ("الصينية", "中文"),
        ["zh-hans"] = ("الصينية المبسطة", "简体中文"),
        ["zh-hant"] = ("الصينية التقليدية", "繁體中文"),
        ["pt"] = ("البرتغالية", "Português"),
        ["pt-pt"] = ("البرتغالية", "Português"),
        ["pt-br"] = ("البرتغالية البرازيلية", "Português"),
        ["nl"] = ("الهولندية", "Nederlands"),
        ["uk"] = ("الأوكرانية", "Українська"),
        ["cs"] = ("التشيكية", "Čeština"),
        ["sv"] = ("السويدية", "Svenska"),
        ["da"] = ("الدنماركية", "Dansk"),
        ["fi"] = ("الفنلندية", "Suomi"),
        ["no"] = ("النرويجية", "Norsk"),
        ["nb"] = ("النرويجية", "Norsk"),
        ["hu"] = ("المجرية", "Magyar"),
        ["ro"] = ("الرومانية", "Română"),
        ["th"] = ("التايلاندية", "ไทย"),
        ["vi"] = ("الفيتنامية", "Tiếng Việt"),
        ["id"] = ("الإندونيسية", "Bahasa Indonesia"),
        ["ar"] = ("العربية", "العربية"),
        ["he"] = ("العبرية", "עברית"),
        ["el"] = ("اليونانية", "Ελληνικά"),
        ["hi"] = ("الهندية", "हिन्दी"),
        ["bg"] = ("البلغارية", "Български")
    };

    private static readonly Dictionary<string, string> EnglishLanguageWords = new(StringComparer.Ordinal)
    {
        ["en"] = "english",
        ["de"] = "german",
        ["fr"] = "french",
        ["es"] = "spanish",
        ["es-419"] = "spanish",
        ["it"] = "italian",
        ["ja"] = "japanese",
        ["ko"] = "korean",
        ["pt"] = "portuguese",
        ["pt-br"] = "portuguese",
        ["pt-pt"] = "portuguese",
        ["ru"] = "russian",
        ["zh"] = "chinese",
        ["zh-hans"] = "chinesesimplified",
        ["zh-hant"] = "chinesetraditional",
        ["pl"] = "polish",
        ["tr"] = "turkish",
        ["th"] = "thai",
        ["nl"] = "dutch",
        ["sv"] = "swedish",
        ["da"] = "danish",
        ["fi"] = "finnish",
        ["no"] = "norwegian",
        ["nb"] = "norwegian",
        ["cs"] = "czech",
        ["hu"] = "hungarian",
        ["ro"] = "romanian",
        ["uk"] = "ukrainian",
        ["vi"] = "vietnamese",
        ["id"] = "indonesian",
        ["ar"] = "arabic",
        ["he"] = "hebrew",
        ["el"] = "greek",
        ["hi"] = "hindi",
        ["bg"] = "bulgarian"
    };

    public static string NormalizeLocaleKey(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return "";
        string trimmed = token.Trim();
        string hyphenated = trimmed.Replace('_', '-');

        if (LocaleAliases.TryGetValue(hyphenated, out string? direct))
            return direct;

        string compact = StripSeparatorsAndSpaces(trimmed);
        if (compact.Length > 0 && LocaleAliases.TryGetValue(compact, out string? compactAlias))
            return compactAlias;

        string[] parts = hyphenated.Split('-', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2)
        {
            string primary = LocaleAliases.TryGetValue(parts[0], out string? mappedPrimary)
                ? mappedPrimary
                : ToLowerAscii(parts[0]);

            // Handle mapped primary that already carries script/region (e.g. zhs-CN -> zh-hans)
            if (primary.Contains('-'))
                return primary;

            string[] normalizedParts = new string[parts.Length];
            normalizedParts[0] = primary;
            for (int i = 1; i < parts.Length; i++)
                normalizedParts[i] = ToLowerAscii(parts[i]);

            string joined = string.Join('-', normalizedParts);
            if (LocaleAliases.TryGetValue(joined, out string? joinedAlias))
                return joinedAlias;

            return joined;
        }

        return ToLowerAscii(hyphenated);
    }

    public static string GetBaseLanguageCode(string? token)
    {
        string key = NormalizeLocaleKey(token);
        if (key.Length == 0) return "";
        int dash = key.IndexOf('-');
        return dash > 0 ? key[..dash] : key;
    }

    public static string GetPrimaryLanguageSubtag(string? token)
    {
        string key = NormalizeLocaleKey(token);
        if (key.Length == 0) return "";
        if (key is "zh-hans" or "zh-hant" or "pt-br" or "pt-pt" or "es-419")
            return key;
        int dash = key.IndexOf('-');
        return dash > 0 ? key[..dash] : key;
    }

    public static bool LocalesMatch(string? a, string? b)
    {
        string na = NormalizeLocaleKey(a);
        string nb = NormalizeLocaleKey(b);
        if (na.Length == 0 || nb.Length == 0) return false;
        if (string.Equals(na, nb, StringComparison.Ordinal)) return true;

        bool aHasDash = na.Contains('-');
        bool bHasDash = nb.Contains('-');
        if (aHasDash != bHasDash)
            return string.Equals(GetBaseLanguageCode(na), GetBaseLanguageCode(nb), StringComparison.Ordinal);

        return false;
    }

    public static string GetArabicAndNativeDisplayName(string localeToken)
    {
        if (string.IsNullOrWhiteSpace(localeToken)) return "";
        string trimmed = localeToken.Trim();
        string normalized = NormalizeLocaleKey(trimmed);
        if (normalized.Length == 0) return trimmed;

        string displayCode = FormatBcp47DisplayCode(trimmed, normalized);
        string primary = GetPrimaryLanguageSubtag(normalized);
        string baseCode = GetBaseLanguageCode(normalized);

        if (DisplayNames.TryGetValue(normalized, out var entry)
            || DisplayNames.TryGetValue(primary, out entry)
            || DisplayNames.TryGetValue(baseCode, out entry))
        {
            return string.Equals(entry.Arabic, entry.Native, StringComparison.Ordinal)
                ? $"{entry.Arabic} ({displayCode})"
                : $"{entry.Arabic} ({entry.Native} — {displayCode})";
        }

        try
        {
            var culture = CultureInfo.GetCultureInfo(displayCode);
            if (!string.IsNullOrWhiteSpace(culture.NativeName)
                && !culture.EnglishName.StartsWith("Unknown Language", StringComparison.OrdinalIgnoreCase))
            {
                string label = string.IsNullOrWhiteSpace(culture.DisplayName) ? culture.NativeName : culture.DisplayName;
                return string.Equals(label, culture.NativeName, StringComparison.OrdinalIgnoreCase)
                    ? $"{culture.NativeName} ({displayCode})"
                    : $"{label} ({culture.NativeName} — {displayCode})";
            }
        }
        catch (CultureNotFoundException)
        {
            // Fall through to raw token display.
        }

        return displayCode;
    }

    public static string? ExtractParenthesizedLocale(string resourcePath)
    {
        string p = StripContainerPrefix(resourcePath);
        string fileName = Path.GetFileNameWithoutExtension(p);
        return TryFindParenthesizedLocaleSpan(fileName, out int start, out int length)
            ? fileName.Substring(start, length)
            : null;
    }

    public static string? ExtractAnyPathLocale(string resourcePath) =>
        ExtractPathLocale(resourcePath) ?? ExtractParenthesizedLocale(resourcePath);

    public static bool TryBuildSiblingLocalePath(string sourcePath, string targetLocaleToken, out string candidatePath)
    {
        candidatePath = "";
        if (string.IsNullOrWhiteSpace(sourcePath) || string.IsNullOrWhiteSpace(targetLocaleToken))
            return false;

        string target = targetLocaleToken.Trim();
        int bar = sourcePath.LastIndexOf(" | ", StringComparison.Ordinal);
        string prefix = bar >= 0 ? sourcePath[..(bar + 3)] : "";
        string inner = (bar >= 0 ? sourcePath[(bar + 3)..] : sourcePath).Replace('\\', '/');

        // 1. Directory segment locale replacement (mirrors ExtractPathLocale priority)
        int lastSlash = inner.LastIndexOf('/');
        if (lastSlash > 0)
        {
            int segStart = 0;
            while (segStart < lastSlash)
            {
                int nextSlash = inner.IndexOf('/', segStart);
                if (nextSlash < 0 || nextSlash > lastSlash) break;
                int segLen = nextSlash - segStart;
                if (segLen > 0)
                {
                    string seg = inner.Substring(segStart, segLen);
                    if (IsKnownLocaleToken(seg))
                    {
                        string filePart = inner[(lastSlash + 1)..];
                        string updatedFilePart = filePart;
                        if (TryRewriteFileNameLocale(filePart, inner, target, requiredSourceLocale: seg, out string rewrittenFile))
                            updatedFilePart = rewrittenFile;

                        string dirBefore = inner[..segStart];
                        string dirAfter = inner[nextSlash..(lastSlash + 1)];
                        candidatePath = prefix + dirBefore + target + dirAfter + updatedFilePart;
                        return true;
                    }
                }
                segStart = nextSlash + 1;
            }
        }

        // 2. Filename locale replacement (exact name, dotted suffix, delimited token, or parenthesized Unity bundle)
        string dirPrefix = lastSlash >= 0 ? inner[..(lastSlash + 1)] : "";
        string fileName = lastSlash >= 0 ? inner[(lastSlash + 1)..] : inner;
        if (TryRewriteFileNameLocale(fileName, inner, target, requiredSourceLocale: null, out string newFileName))
        {
            candidatePath = prefix + dirPrefix + newFileName;
            return true;
        }

        return false;
    }

    private static bool TryRewriteFileNameLocale(
        string fileName,
        string fullInnerPath,
        string targetLocale,
        string? requiredSourceLocale,
        out string rewrittenFileName)
    {
        rewrittenFileName = fileName;
        if (string.IsNullOrWhiteSpace(fileName)) return false;

        string ext = Path.GetExtension(fileName);
        string fileNoExt = ext.Length > 0 ? fileName[..^ext.Length] : fileName;

        // 2a. Entire stem is a known locale token (e.g. en.po -> de.po)
        if (IsKnownLocaleToken(fileNoExt))
        {
            if (requiredSourceLocale != null && !LocalesMatch(fileNoExt, requiredSourceLocale))
                return false;
            rewrittenFileName = targetLocale + ext;
            return true;
        }

        // 2b. Dotted suffix before extension (e.g. menu.en.translation -> menu.fr.translation)
        int dot = fileNoExt.LastIndexOf('.');
        if (dot >= 0 && dot + 1 < fileNoExt.Length)
        {
            string suffix = fileNoExt[(dot + 1)..];
            if (IsKnownLocaleToken(suffix))
            {
                if (requiredSourceLocale != null && !LocalesMatch(suffix, requiredSourceLocale))
                    return false;
                rewrittenFileName = fileNoExt[..(dot + 1)] + targetLocale + ext;
                return true;
            }
        }

        // 2c. Parenthesized locale in filename (e.g. localization-string-tables-english(en)_assets_all.bundle)
        if (TryFindParenthesizedLocaleSpan(fileNoExt, out int parenStart, out int parenLen))
        {
            string parenLocale = fileNoExt.Substring(parenStart, parenLen);
            if (requiredSourceLocale != null && !LocalesMatch(parenLocale, requiredSourceLocale))
                return false;

            int openIdx = parenStart - 1;
            int closeIdx = parenStart + parenLen;
            string after = fileNoExt[closeIdx..];
            string before = fileNoExt[..openIdx];

            // If immediately preceded by a matching English language word (e.g. "english(en)"),
            // update that language word cleanly when we know the target language's English word.
            int wordStart = before.Length;
            while (wordStart > 0 && char.IsLetter(before[wordStart - 1]))
                wordStart--;
            if (wordStart < before.Length)
            {
                string precedingWord = before[wordStart..];
                if (LocalesMatch(precedingWord, parenLocale))
                {
                    string targetPrimary = GetPrimaryLanguageSubtag(targetLocale);
                    string targetBase = GetBaseLanguageCode(targetLocale);
                    if (EnglishLanguageWords.TryGetValue(targetPrimary, out string? replacementWord)
                        || EnglishLanguageWords.TryGetValue(targetBase, out replacementWord))
                    {
                        replacementWord = MatchWordCasing(precedingWord, replacementWord);
                        before = before[..wordStart] + replacementWord;
                    }
                }
            }

            rewrittenFileName = before + "(" + targetLocale + after + ext;
            return true;
        }

        // 2d. Delimited tokens in stem (mirrors ExtractPathLocale lines 167-194 using exact spans)
        var spans = SplitTokenSpans(fileNoExt);
        if (spans.Count >= 2)
        {
            for (int i = spans.Count - 2; i >= 0; i--)
            {
                string pair = spans[i].Text + "_" + spans[i + 1].Text;
                if (IsKnownLocaleToken(pair))
                {
                    if (requiredSourceLocale != null && !LocalesMatch(pair, requiredSourceLocale))
                        return false;
                    int replaceStart = spans[i].Start;
                    int replaceEnd = spans[i + 1].End;
                    rewrittenFileName = fileNoExt[..replaceStart] + targetLocale + fileNoExt[replaceEnd..] + ext;
                    return true;
                }
            }

            bool dedicatedExt = DedicatedLocalizationExtensions.Contains(ext);
            bool inLocContext = dedicatedExt || IsLocalizationContextPath(fullInnerPath);
            for (int i = spans.Count - 1; i >= 0; i--)
            {
                string tok = spans[i].Text;
                if (!KnownLocaleCodes.Contains(tok)) continue;
                bool matched = tok.Length >= 5
                    || (inLocContext && (tok.Length >= 3
                        || !AmbiguousShortLocaleTokens.Contains(tok)
                        || (dedicatedExt && i == spans.Count - 1)));
                if (!matched) continue;

                if (requiredSourceLocale != null && !LocalesMatch(tok, requiredSourceLocale))
                    return false;

                rewrittenFileName = fileNoExt[..spans[i].Start] + targetLocale + fileNoExt[spans[i].End..] + ext;
                return true;
            }
        }

        return false;
    }

    private static bool TryFindParenthesizedLocaleSpan(string text, out int start, out int length)
    {
        start = 0;
        length = 0;
        int searchFrom = text.Length;
        while (searchFrom > 0)
        {
            int close = text.LastIndexOf(')', searchFrom - 1);
            if (close < 0) break;
            int open = text.LastIndexOf('(', close);
            if (open < 0) break;

            int innerStart = open + 1;
            int innerLen = close - innerStart;
            if (innerLen is >= 2 and <= 16)
            {
                string candidate = text.Substring(innerStart, innerLen).Trim();
                if (IsKnownLocaleToken(candidate))
                {
                    start = innerStart;
                    length = innerLen;
                    return true;
                }
            }

            searchFrom = open;
        }
        return false;
    }

    private static List<(int Start, int End, string Text)> SplitTokenSpans(string text)
    {
        var spans = new List<(int Start, int End, string Text)>();
        int idx = 0;
        while (idx < text.Length)
        {
            while (idx < text.Length && PathTokenSeparators.Contains(text[idx]))
                idx++;
            if (idx >= text.Length) break;
            int start = idx;
            while (idx < text.Length && !PathTokenSeparators.Contains(text[idx]))
                idx++;
            spans.Add((start, idx, text[start..idx]));
        }
        return spans;
    }

    private static string FormatBcp47DisplayCode(string rawToken, string normalizedKey)
    {
        string rawHyphen = rawToken.Replace('_', '-');
        string[] rawParts = rawHyphen.Split('-', StringSplitOptions.RemoveEmptyEntries);
        string baseLang = GetBaseLanguageCode(normalizedKey);

        bool rawLooksBcp47 = rawParts.Length is >= 1 and <= 3
            && string.Equals(ToLowerAscii(rawParts[0]), baseLang, StringComparison.Ordinal)
            && rawParts.All(p => p.Length is >= 2 and <= 4 && p.All(char.IsLetterOrDigit));

        string[] parts = rawLooksBcp47
            ? rawParts
            : normalizedKey.Split('-', StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length == 0) return rawToken;

        string[] formatted = new string[parts.Length];
        formatted[0] = ToLowerAscii(parts[0]);
        for (int i = 1; i < parts.Length; i++)
        {
            string part = parts[i];
            if (part.Length == 4 && part.All(char.IsLetter))
                formatted[i] = char.ToUpperInvariant(part[0]) + ToLowerAscii(part[1..]);
            else if (part.Length == 2 && part.All(char.IsLetter))
                formatted[i] = part.ToUpperInvariant();
            else
                formatted[i] = part;
        }
        return string.Join('-', formatted);
    }

    private static string StripSeparatorsAndSpaces(string value)
    {
        Span<char> buffer = value.Length <= 128 ? stackalloc char[value.Length] : new char[value.Length];
        int written = 0;
        foreach (char c in value)
        {
            if (char.IsLetterOrDigit(c))
                buffer[written++] = c;
        }
        return new string(buffer[..written]);
    }

    private static string ToLowerAscii(string value)
    {
        bool needsChange = false;
        foreach (char c in value)
        {
            if (c is >= 'A' and <= 'Z')
            {
                needsChange = true;
                break;
            }
        }
        if (!needsChange) return value;

        Span<char> buffer = value.Length <= 128 ? stackalloc char[value.Length] : new char[value.Length];
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            buffer[i] = c is >= 'A' and <= 'Z' ? (char)(c + ('a' - 'A')) : c;
        }
        return new string(buffer);
    }

    private static string MatchWordCasing(string template, string replacement)
    {
        if (template.Length == 0 || replacement.Length == 0) return replacement;
        if (template.All(char.IsUpper)) return replacement.ToUpperInvariant();
        if (char.IsUpper(template[0])) return char.ToUpperInvariant(replacement[0]) + replacement[1..];
        return replacement;
    }

    internal static bool IsLocaleSubtagPair(string token)
    {
        int sep = token.IndexOfAny(LocaleSubtagSeparators);
        return sep > 0 && token.LastIndexOfAny(LocaleSubtagSeparators) == sep;
    }
}
