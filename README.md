<p align="center">
  <img src="docs/assets/locara-banner.jpg" alt="Locara — PC Game Arabic Localization Studio" width="100%" />
</p>

**Locara Studio 2.0.0** · [Changes](CHANGELOG.md) · [Windows guide](docs/Windows-Release.md)

استخرج نصوص اللعبة، ترجمها وراجع العرض العربي، ثم ثبّت التعريب أو شاركه مع اللاعبين. يعمل Locara على Windows x64 ويحفظ مشاريعك محليًا.

Extract game text, review Arabic translations, and install or share a localization package. Locara runs on Windows x64 and stores projects locally.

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

**Locara** استوديو مجاني ومفتوح المصدر لتعريب ألعاب الحاسوب على نظام **Windows** — يحفظ المشاريع محليًا. عند استخدام مزوّد سحابي تُرسل إليه النصوص المطلوبة للترجمة، وقد تُحتسب رسوم. يستخدم فحص التحديثات GitHub ويمكن تعطيله.

### التحميل والتشغيل

1. نزّل ملف `Locara-windows-x64.zip` من [أحدث إصدار (Releases)](../../releases/latest).
2. فك الضغط في أي مجلد وشغّل `Locara.Desktop.exe` مباشرةً *(لا يحتاج تثبيت .NET)*.

### سير العمل في 4 مراحل

| المرحلة | الوظيفة |
|---|---|
| **1. الملفات ودليل المشروع** | استيراد لعبة من Steam أو مجلد أو ملف، وفصل نصوص اللعبة الحقيقية تلقائياً مع **دليل مشروع موجّه من 9 خطوات**، وفحص تغطية الحزم (`Scan coverage`) قبل البدء. |
| **2. البوتات والأدوار** | ترجمة سياقية عبر 3 بوتات مترابطة مع أوضاع سرعة واضحة (`سريع` / `متوازن` / `احترافي`)، وتوزيع اختياري للنماذج حسب الدور (واجهات، حوارات، إصلاح)، وذاكرة عالم وشخصيات اختيارية، وقياس أداء النماذج المحلية (`Local benchmark`). |
| **3. المحرّر وفحص العربية** | محرّر مقسّم مع معاينة لتشكيل العربية والتفافها، و**نافذة فحص العربية وسجل الإصلاح والتراجع**، ومراجعة الحوارات، وفحص الرموز والمعجم وطول الواجهة، وتبادل حزم التعريب الخفيفة (`.locara-patch.json`) وCSV. |
| **المشاركة والاستيراد** | أنشئ ZIP بمثبّت مستقل للاعب أو استورد نصوصًا للمراجعة من مترجم آخر. [دليل المشاركة والاستعادة](docs/Windows-Release.md) |
| **4. التثبيت والأدلة** | حقن خط عربي تلقائي، معاينة قبل التثبيت، خيار الحقن في **فتحة لغة ثانية** دون مساس بالإنجليزية، وتثبيت مباشر مع استعادة موثّقة ببصمة SHA-256، والتحقق المستقل من المخرجات (`Verify output`) وتصدير تقرير الأدلة (`Project Evidence`). |

### صور من الاستوديو

*ابدأ مشروع تعريب من مجلد اللعبة أو من ملف ترجمة.*

![شاشة مشاريع التعريب في Locara](docs/assets/screenshots/studio-projects-ar.png)

*راجع النص الأصلي والترجمة ومعاينة العرض العربي قبل الاعتماد. اللقطات من مشروع تجريبي.*

![محرر Locara يعرض النص الإنكليزي وترجمته العربية ومعاينة طول السطر](docs/assets/screenshots/studio-editor-ar.png)

| مثال من نصوص الألعاب | ترجمة عربية |
|---|---|
| Continue adventure | تابع المغامرة |
| Welcome back, {0}! | أهلًا بعودتك، {0}! |
| Open inventory | افتح الحقيبة |

*عند مشاركة تعريب، اختر اللغات التي تتضمنها الحزمة. اللاعب يختار إحداها في المثبّت ثم يختار اللغة نفسها داخل اللعبة.*

<img src="docs/assets/screenshots/player-language-ar.png" alt="نافذة اختيار لغة الاستبدال لحزمة اللاعب" width="560" />

### عرض العربية في Unreal

ابدأ بالوضع المنطقي إذا كانت اللعبة تعرض العربية بصورة سليمة. جرّب تشكيل الحوارات والمتحدثين فقط إذا ظهرت الحروف مفككة. يمكنك تثبيت تسميات الواجهة لليسار عند التداخل أو تخصيص مجموعة نصوص. اكتشاف المكالمات والأسماء **تجريبي ومتوقف افتراضيًا**. تبقى الأولوية لاختيارك اليدوي. [دليل الإعدادات والتراجع](docs/Windows-Release.md).

### المحرّكات والصيغ المدعومة

| المحرّك / الصيغة | الدعم المدمج |
|---|---|
| **Unity** | جداول I2 Localization، حزم Addressables (`.bundle`)، النصوص المدمجة، `XUnity.AutoTranslator`، ترقيع خطوط TextMeshPro (المنفردة والمنقسمة في Unity 2021+ / Unity 6)، وملحق `Locara.UnityRtlFix` للكلاسيكي. |
| **Unreal Engine 4 / 5** | ملفات `.locres`، جداول `UStringTable` (`.uasset` + `.uexp`)، وحزم `.pak` (بما فيها `Zlib/LZ4/Oodle` وفك تشفير AES-256 وحزم UE5 IoStore)، مع حقن خطوط عربية+لاتينية. |
| **Godot 3 / 4** | حزم `.pck` (حتى Godot 4.5+) وملفات `.translation` الثنائية والنصوص المفتوحة. |
| **GameMaker** | ملفات `data.win` / `game.unx` / `game.ios` (`STRG`) بتصفية بنيوية للنصوص البشرية وإعادة بناء آمنة للمحاذاة، مع ملفات الترجمة الخارجية. |
| **Source Engine** | ملفات `KeyValues 1` المفتوحة (`resource/*_<locale>.txt` مع `gameinfo.txt`) مع حفظ الترميز ورموز Valve. |
| **Creation Engine** | جداول نصوص UTF-8 (`.strings`، `.dlstrings`، `.ilstrings` المرتبطة بـ `.esm/.esp/.esl`) مع فحص تحقق مستقل للمخرجات. |
| **محرّكات أخرى** | Ren’Py وRPG Maker MV / MZ. |
| **صيغ مفتوحة** | JSON / JSONC، CSV / TSV، XML / XLIFF، INI، YAML، TOML، `.strings`، Lua، PO / POT، XLSX، وأرشيفات ZIP. |

> **ملاحظة:** الألعاب ذات الحزم الثنائية المغلقة الخاصة أو النصوص المدمجة داخل الملف التنفيذي بدون ملفات لغة مفتوحة لا يمكن استخراج نصوصها تلقائياً.

### أبرز القدرات

- **واجهة Locara Studio (داكن / فاتح):** شريط علوي متجاوب، اختصارات سريعة (`Ctrl+0` و`Ctrl+1..4`)، وتحديث ذاتي موثّق بـ SHA-256 عبر GitHub Releases فقط.
- **حماية الرموز وجودة الواجهة:** يحافظ على المتغيرات والألوان والوسوم (`{0}`، `%s`، `<color>`، `[tag]`) مع بوابة جودة قبل البناء واختصار تلقائي للفيض في أزرار الواجهة.
- **توفير التوكنز والتكلفة:** ذاكرة ترجمة مشتركة عابرة للمشاريع، تصفية محلية لفئات النصوص (مثل تعريب الحوارات فقط)، ودعم كاش مطالبات Anthropic مع تتبّع لحظي للتكلفة.
- **حفظ المفاتيح والاستعادة:** دعم Gemini وAnthropic وDeepSeek وAzure وأي خادم متوافق مع OpenAI مع إمكانية حفظ المفاتيح في Windows Credential Manager، ونسخ احتياطي واستعادة بضغطة زر.

للاطّلاع على سجل التغييرات التفصيلي لكل إصدار راجع [صفحة الإصدارات (Releases)](../../releases) ودليل التشغيل في [docs/Windows-Release.md](docs/Windows-Release.md).

</div>

---

## English

**Locara** is a free, open-source, local-first **Windows** desktop studio and CLI for translating PC games into Arabic. Projects are stored locally. Cloud translation sends the requested text to your chosen provider and may incur charges. Update checks contact GitHub and can be disabled.

### Quick Start

1. Download `Locara-windows-x64.zip` from the [Latest Release](../../releases/latest).
2. Extract anywhere and launch `Locara.Desktop.exe` *(self-contained — no .NET install required)*.

### 4-Stage Studio Workflow

| Stage | What It Does |
|---|---|
| **1. Files & Guided Workflow** | Import from Steam, a game folder, or a single file; separate real translatable text automatically with a **nine-step Project guide**, live freshness/recovery checks, and **Scan coverage** drill-down. |
| **2. Bot Studio & Role Models** | Context-aware 3-bot pipeline with visible `Fast` / `Balanced` / `Professional` speed presets (`SpeedMode`), optional per-role models (`UiModel`, `DialogueModel`, `RecoveryModel`), opt-in World & Character Memory, upfront preview budget preflight, and synthetic **Local benchmark**. |
| **3. Split Editor & Arabic Inspection** | Side-by-side writing desk with live Arabic shaping/wrapping preview, paginated **Arabic inspection & selective repair undo**, **Dialogue review**, token/glossary/UI-length guards, and `.locara-patch.json` & CSV exchange. |
| **Share and import** | Create a ZIP with standalone Windows x64 setup for a compatible game, or exchange approved text with other translators. Imported text awaits review by default. |
| **4. Font, Install & Evidence** | Built-in & custom Arabic font injection, pre-build QA gate, optional **secondary target-language slot** injection (keeping English untouched), transactional SHA-256 backup/restore, independent **Verify output** (`OutputEvidence` v2), and non-overwriting **Project evidence** export. |

### Studio screenshots

The review desk shows the source line, editable Arabic translation, a length check, and a live display preview. The screenshot uses a sample project.

![Locara's English review desk with an Arabic translation](docs/assets/screenshots/studio-editor-en.png)

See the [Arabic screenshots](#صور-من-الاستوديو) for project creation and replacement-language selection.

### Supported Engines & Formats

| Engine / Format | Built-In Support |
|---|---|
| **Unity** | I2 Localization, Addressables `.bundle`, `TextAsset`, `XUnity.AutoTranslator` (BepInEx), single & split TextMeshPro font patching (Unity 2021+ TMP 3.0 & Unity 6 TMP 3.2), and `Locara.UnityRtlFix` classic RTL reflow plugin. |
| **Unreal Engine 4 / 5** | `.locres`, standalone & split `UStringTable` (`.uasset` + `.uexp`), `.pak` v4–v12 (`Zlib/Gzip/LZ4/Oodle` + AES-256 when key provided), UE5 IoStore stream patching, and bilingual `.ufont`/`.ttf` injection. |
| **Godot 3 / 4** | `.pck` v2/v3 archives (including Godot 4.5+) and binary `.translation` (`RSRC`/`RSCC`) plus standard text files. |
| **GameMaker** | Streamed `data.win` / `game.unx` / `game.ios` `STRG` patching with structural human-string filtering and aligned `TXTR`/`AUDO` rebuilding, plus external text files. |
| **Source Engine** | Loose `KeyValues 1` catalogs (`resource/*_<locale>.txt` with `gameinfo.txt`) with BOM/lexical preservation and Valve token checks. |
| **Creation Engine** | Strict UTF-8 binary string tables (`.strings`, `.dlstrings`, `.ilstrings` paired with `.esm/.esp/.esl`) with independent output verification. |
| **Other Engines** | Ren’Py and RPG Maker MV / MZ. |
| **Open Formats** | JSON / JSONC, CSV / TSV, XML / XLIFF, INI, YAML, TOML, `.strings`, Lua, PO / POT, XLSX, and ZIP archives. |

> **Note:** Games using proprietary closed binary packs or hardcoding text inside executables without accessible localization files cannot be extracted automatically.

### Unreal Arabic display

Keep logical text for games that already render Arabic correctly. Try pre-shaping subtitles and speakers if dialogue appears disconnected. Left anchoring can help overlapping UI labels. Use text groups for exceptions. **Experimental call and speaker detection is off by default** and runs locally in subtitles mode. Only strong matches get extra shaping. Review other suggestions in text groups. Manual overrides take priority. Rebuild or update the installation after changing display options. The game controls clipping, speaker placement and animated text reveal.

### Key Capabilities

- **Locara Studio UI (Dark / Light):** Responsive frameless Windows 11 studio shell, keyboard shortcuts (`Ctrl+0`, `Ctrl+1..4`), and opt-out SHA-256 verified self-updates from GitHub Releases.
- **Token & UI-Length Safety:** Preserves placeholders and rich-text tags (`{0}`, `%s`, `<color>`, `[tag]`), runs a 4-category pre-build QA gate, and offers guarded bot shortening for UI overflow.
- **Cost & Token Efficiency:** Cross-project Shared Translation Memory, zero-token local content-category filtering (e.g., Dialogue & Subtitles only), and Anthropic ephemeral prompt caching with live telemetry.
- **Bring Your Own Key & Safe Deployment:** Supports Gemini, Anthropic, DeepSeek, Azure, and OpenAI-compatible endpoints (optional key storage in Windows Credential Manager) plus transactional in-place install and 1-click rollback.

See [Releases](../../releases) for full version changelogs.

---

## Build from Source & CLI

Install the exact [.NET SDK version in global.json](global.json) on Windows. The Windows packaging step uses SDK-specific locked dependencies.

```powershell
dotnet restore Locara.slnx --locked-mode
dotnet build Locara.slnx -c Release --no-restore -p:TreatWarningsAsErrors=true
dotnet test Locara.slnx -c Release --no-build
powershell -ExecutionPolicy Bypass -File scripts/Test-WindowsPackage.Tests.ps1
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
