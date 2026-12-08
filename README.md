<p align="center">
  <img src="docs/assets/locara-banner.jpg" alt="Locara — PC Game Arabic Localization Studio" width="100%" />
</p>

<p align="center">
  <a href="#العربية"><strong>العربية</strong></a>
  &nbsp;·&nbsp;
  <a href="#english"><strong>English</strong></a>
  &nbsp;·&nbsp;
  <a href="../../releases/latest"><strong>Download Latest Release</strong></a>
  &nbsp;·&nbsp;
  <a href="docs/Windows-Release.md">Windows Guide</a>
  &nbsp;·&nbsp;
  <a href="ARCHITECTURE.md">Architecture</a>
</p>

---

<div dir="rtl">

## العربية

**Locara** استوديو مجاني ومفتوح المصدر لتعريب ألعاب الحاسوب على نظام **Windows** — يعمل محلياً بالكامل على جهازك بدون خوادم خارجية أو تتبّع.

### التحميل والتشغيل

1. نزّل ملف `Locara-windows-x64.zip` من [أحدث إصدار (Releases)](../../releases/latest).
2. فك الضغط في أي مجلد وشغّل `Locara.Desktop.exe` مباشرةً *(لا يحتاج تثبيت .NET)*.

### سير العمل في 4 مراحل

| المرحلة | الوظيفة |
|---|---|
| **1. الملفات** | استيراد لعبة من Steam أو مجلد أو ملف، وفصل نصوص اللعبة الحقيقية تلقائياً عن ملفات الإعدادات واللغات الأخرى مع معاينة العيّنات. |
| **2. البوتات** | ترجمة سياقية عبر 3 بوتات مترابطة (الكشّاف والعالم، المترجم بذاكرة مشهد، والمدقق) بمفتاح API الخاص بك، مع اختيار فئات النصوص وإيقاف مؤقت آمن. |
| **3. المحرّر** | محرّر مقسّم مع معاينة عربية حيّة داخل صندوق اللعبة، وفحص الرموز والمعجم وطول الواجهة، وتبادل حزم التعريب الخفيفة (`.locara-patch.json`) وCSV. |
| **4. التثبيت** | حقن خط عربي تلقائي، معاينة قبل التثبيت، خيار الحقن في **فتحة لغة ثانية** دون مساس بالإنجليزية، وتثبيت مباشر مع استعادة موثّقة ببصمة SHA-256. |

### المحرّكات والصيغ المدعومة

| المحرّك / الصيغة | الدعم المدمج |
|---|---|
| **Unity** | جداول I2 Localization، حزم Addressables (`.bundle`)، النصوص المدمجة، `XUnity.AutoTranslator`، ترقيع خطوط TextMeshPro (المنفردة والمنقسمة في Unity 2021+ / Unity 6)، وملحق `Locara.UnityRtlFix` للكلاسيكي. |
| **Unreal Engine 4 / 5** | ملفات `.locres`، جداول `UStringTable` (`.uasset` + `.uexp`)، وحزم `.pak` (بما فيها `Zlib/LZ4/Oodle` وفك تشفير AES-256 وحزم UE5 IoStore)، مع حقن خطوط عربية+لاتينية. |
| **Godot 3 / 4** | حزم `.pck` (حتى Godot 4.5+) وملفات `.translation` الثنائية والنصوص المفتوحة. |
| **GameMaker** | ملفات `data.win` / `game.unx` / `game.ios` (`STRG`) بتصفية بنيوية للنصوص البشرية وإعادة بناء آمنة للمحاذاة، مع ملفات الترجمة الخارجية. |
| **محرّكات أخرى** | Ren’Py وRPG Maker MV / MZ. |
| **صيغ مفتوحة** | JSON / JSONC، CSV / TSV، XML / XLIFF، INI، YAML، TOML، `.strings`، Lua، PO / POT، XLSX، وأرشيفات ZIP. |

> **ملاحظة:** الألعاب ذات الحزم الثنائية المغلقة الخاصة أو النصوص المدمجة داخل الملف التنفيذي بدون ملفات لغة مفتوحة لا يمكن استخراج نصوصها تلقائياً.

### أبرز القدرات

- **واجهة Locara Atlas v2 (داكن / فاتح):** شريط علوي متجاوب، اختصارات سريعة (`Ctrl+0` و`Ctrl+1..4`)، وتحديث ذاتي موثّق بـ SHA-256 عبر GitHub Releases فقط.
- **حماية الرموز وجودة الواجهة:** يحافظ على المتغيرات والألوان والوسوم (`{0}`، `%s`، `<color>`، `[tag]`) مع بوابة جودة قبل البناء واختصار تلقائي للفيض في أزرار الواجهة.
- **توفير التوكنز والتكلفة:** ذاكرة ترجمة مشتركة عابرة للمشاريع، تصفية محلية لفئات النصوص (مثل تعريب الحوارات فقط)، ودعم كاش مطالبات Anthropic مع تتبّع لحظي للتكلفة.
- **أمان وخصوصية كاملة:** دعم Gemini وAnthropic وDeepSeek وAzure وأي خادم متوافق مع OpenAI مع حفظ المفاتيح في Windows Credential Manager، ونسخ احتياطي واستعادة بضغطة زر.

للاطّلاع على سجل التغييرات التفصيلي لكل إصدار راجع [صفحة الإصدارات (Releases)](../../releases) ودليل التشغيل في [docs/Windows-Release.md](docs/Windows-Release.md).

</div>

---

## English

**Locara** is a free, open-source, local-first **Windows** desktop studio and CLI for translating PC games into Arabic — running entirely on your machine with zero external servers or telemetry.

### Quick Start

1. Download `Locara-windows-x64.zip` from the [Latest Release](../../releases/latest).
2. Extract anywhere and launch `Locara.Desktop.exe` *(self-contained — no .NET install required)*.

### 4-Stage Studio Workflow

| Stage | What It Does |
|---|---|
| **1. Files** | Import from Steam, a game folder, or a single file; automatically separates real translatable text from technical/secondary-locale files with live sample preview. |
| **2. Bot Studio** | Context-aware 3-bot pipeline (Lore Scout, Scene Translator with rolling memory, Smart Auditor) using your own API key, selective content categories, and graceful pause-after-batch. |
| **3. Split Editor** | Side-by-side writing desk with live in-game Arabic shaping/wrapping preview, token/glossary/UI-length guards, and lightweight `.locara-patch.json` & CSV exchange. |
| **4. Font & Install** | Built-in & custom Arabic font injection, pre-build QA gate, optional **secondary target-language slot** injection (keeping English untouched), and transactional SHA-256 backup/restore. |

### Supported Engines & Formats

| Engine / Format | Built-In Support |
|---|---|
| **Unity** | I2 Localization, Addressables `.bundle`, `TextAsset`, `XUnity.AutoTranslator` (BepInEx), single & split TextMeshPro font patching (Unity 2021+ TMP 3.0 & Unity 6 TMP 3.2), and `Locara.UnityRtlFix` classic RTL reflow plugin. |
| **Unreal Engine 4 / 5** | `.locres`, standalone & split `UStringTable` (`.uasset` + `.uexp`), `.pak` v4–v12 (`Zlib/Gzip/LZ4/Oodle` + AES-256 when key provided), UE5 IoStore stream patching, and bilingual `.ufont`/`.ttf` injection. |
| **Godot 3 / 4** | `.pck` v2/v3 archives (including Godot 4.5+) and binary `.translation` (`RSRC`/`RSCC`) plus standard text files. |
| **GameMaker** | Streamed `data.win` / `game.unx` / `game.ios` `STRG` patching with structural human-string filtering and aligned `TXTR`/`AUDO` rebuilding, plus external text files. |
| **Other Engines** | Ren’Py and RPG Maker MV / MZ. |
| **Open Formats** | JSON / JSONC, CSV / TSV, XML / XLIFF, INI, YAML, TOML, `.strings`, Lua, PO / POT, XLSX, and ZIP archives. |

> **Note:** Games using proprietary closed binary packs or hardcoding text inside executables without accessible localization files cannot be extracted automatically.

### Key Capabilities

- **Locara Atlas v2 UI (Dark / Light):** Responsive frameless Windows 11 studio shell, keyboard shortcuts (`Ctrl+0`, `Ctrl+1..4`), and opt-out SHA-256 verified self-updates from GitHub Releases.
- **Token & UI-Length Safety:** Preserves placeholders and rich-text tags (`{0}`, `%s`, `<color>`, `[tag]`), runs a 4-category pre-build QA gate, and offers guarded bot shortening for UI overflow.
- **Cost & Token Efficiency:** Cross-project Shared Translation Memory, zero-token local content-category filtering (e.g., Dialogue & Subtitles only), and Anthropic ephemeral prompt caching with live telemetry.
- **Bring Your Own Key & Safe Deployment:** Supports Gemini, Anthropic, DeepSeek, Azure, and OpenAI-compatible endpoints (keys stored in Windows Credential Manager) plus transactional in-place install and 1-click rollback.

See [Releases](../../releases) for full version changelogs.

---

## Build from Source & CLI

Requires [.NET 10 SDK](global.json) on Windows.

```powershell
dotnet restore Locara.slnx --locked-mode
dotnet build Locara.slnx -c Release --no-restore -p:TreatWarningsAsErrors=true
dotnet test Locara.slnx -c Release --no-build
powershell -ExecutionPolicy Bypass -File scripts/Publish-Windows.ps1
```

Run the headless CLI:

```powershell
dotnet run --project src/Locara.Cli -- --help
```

## Documentation & License

- [docs/Windows-Release.md](docs/Windows-Release.md) — Windows end-user guide
- [ARCHITECTURE.md](ARCHITECTURE.md) — Technical architecture & subsystem map
- [THIRD-PARTY-LICENSES.txt](THIRD-PARTY-LICENSES.txt) — Bundled libraries & OFL Arabic fonts
- Licensed under the [MIT License](LICENSE).
