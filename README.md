<p align="center">
  <img src="docs/assets/locara-banner.jpg" alt="Locara — PC Game Arabic Localization Studio" width="100%" />
</p>

<div dir="rtl">

# Locara

أداة مجانية ومفتوحة المصدر لتعريب ألعاب الحاسوب على نظام Windows، تعمل بالكامل على جهازك دون أي خوادم خارجية.

تساعدك Locara على استخراج نصوص اللعبة، وترجمتها يدوياً أو باستخدام مفتاح الذكاء الاصطناعي الخاص بك، ثم تجهيز الخط العربي وعرض الحروف المتصلة بشكل سليم، وتجربة التعريب أو تثبيته مع نسخة احتياطية يمكن استعادتها بضغطة زر.

---

## التحميل والتشغيل

1. نزّل ملف `Locara-windows-x64.zip` من صفحة [الإصدارات (Releases)](../../releases/latest).
2. فك الضغط في أي مجلد وشغّل `Locara.Desktop.exe` مباشرة (لا يحتاج تثبيت .NET).

لدليل الاستخدام الكامل راجع [docs/Windows-Release.md](docs/Windows-Release.md).

---

## الألعاب والصيغ المدعومة

- **Unity:** جداول I2 Localization، حزم Addressables (`.bundle`)، النصوص المدمجة في موارد اللعبة، ملفات `XUnity.AutoTranslator` (BepInEx)، والملفات النصية المفتوحة — مع حقن خط عربي تلقائي، وتشكيل الحروف، والتفاف مناسب للأسطر، وملحق `Locara.UnityRtlFix` الاختياري لإصلاح التفاف الأسطر العربية في ألعاب Unity الكلاسيكية (`UI.Text` / `NGUI`)، وخيار تعطيل التشكيل للألعاب التي تدعم العربية أصلاً.
- **Unreal Engine 4 & 5:** ملفات `.locres` وجداول `StringTable` وحزم `.pak` (بما فيها الضغط بـ `Zlib/Gzip/LZ4/Oodle` والحزم المشفّرة بـ AES-256 عند توفر المفتاح)، مع توليد حزمة تعديل جاهزة `*_Locara_P.pak` أو تحديث حزم UE5 IoStore، وحقن خط عربي+لاتيني تلقائي.
- **Godot 3 & 4:** حزم `.pck` (بما فيها Godot 4.5+) وملفات `.translation` الثنائية وملفات النصوص القياسية.
- **GameMaker:** ملفات `data.win` و`game.unx` و`game.ios` (مقطع نصوص `STRG` المُجمَّع) مع تصفية بنيوية للنصوص البشرية فقط، وإعادة بناء آمنة تحافظ على محاذاة `TXTR`/`AUDO`، ونسخ احتياطي موثّق ببصمة SHA-256 عند التثبيت داخل اللعبة. يُكتب العربي افتراضياً بترميز UTF-8 المنطقي، مع خيار اختياري لتفعيل التشكيل المسبق (`gamemaker_shape_arabic`). كما تُدعم ملفات الترجمة الخارجية.
- **محرّكات أخرى:** Ren’Py، وRPG Maker MV/MZ.
- **ملفات النصوص والأرشيفات:** JSON / JSONC، CSV / TSV، XML / XLIFF، INI، YAML، TOML، `.strings`، Lua، `.txt` داخل مجلدات اللغات، PO / POT، XLSX، وأرشيفات ZIP.

> **ملاحظة:** الألعاب التي تستخدم محركاً خاصاً وتخزّن نصوصها داخل حزم ثنائية مخصّصة (مثل `data.pack`) أو داخل الملف التنفيذي مباشرة بدون ملفات لغة مفتوحة لا يمكن استخراج نصوصها تلقائياً.

---

## المزايا الرئيسية

- **واجهة استوديو عربية حديثة (داكن / فاتح):** أربع مراحل واضحة ومنظّمة (المصدر والملفات ← غرفة البوتات ← المحرّر المقسّم ← الخط والتثبيت)، مع تبديل فوري بين المظهر الداكن والفاتح وتجربة استخدام متجاوبة.
- **تصفية تلقائية للملفات:** يميّز ملفات الترجمة الفعلية عن ملفات الإعدادات التقنية واللغات الأخرى، ويتيح لك التحكم بكل ملف ومعاينة نصوصه قبل بدء الترجمة.
- **غرفة البوتات الذكية المترابطة والمحرّر المقسّم:** تعمل 3 بوتات متخصصة (بوت الكشّاف والعالم، بوتات المشاهد المتسلسلة بذاكرة سياق متحركة ومشاركة مصطلحات حية، وبوت المدقق السياقي) عبر Gemini أو Anthropic أو DeepSeek أو Azure أو أي خادم متوافق مع OpenAI باستخدام مفتاحك الخاص (يُحفظ بأمان في Windows Credential Manager)، إلى جانب محرّر مقسّم يعرض سياق المشهد المحيط مع معجم مصطلحات وتصدير/استيراد CSV.
- **حماية رموز اللعبة وجودة الواجهة:** يحافظ تلقائياً على المتغيرات والألوان والوسوم (`{0}`، `%s`، `<color>`، `[tag]`)، ويوفّر **ذاكرة ترجمة مشتركة عابرة للمشاريع** لتعبئة النصوص المتطابقة 100% وتوفير التوكنز، و**فحص اتّساق المعجم** بعد الترجمة، و**تنبيه طول النص** لأزرار وعناوين الواجهة القصيرة.
- **خطوط عربية جاهزة:** يأتي مع خطوط عربية مفتوحة المصدر (Noto Sans Arabic، Noto Naskh Arabic، IBM Plex Sans Arabic، Amiri)، ويمكنك إضافة أي خط `.ttf` أو `.otf` من جهازك.
- **تجربة وتثبيت آمن وتحديثات هادئة:** يمكنك تجربة التعريب مؤقتاً عبر Steam أو تثبيته بشكل دائم مع نسخة احتياطية كاملة وإرجاع الملفات الأصلية بضغطة زر، مع فحص تحديثات اختياري وهادئ عبر GitHub Releases فقط (بدون أي تتبّع وبخيار إيقاف كامل من الإعدادات).
- **معاينة عربية حيّة داخل المحرّر (v1.5.0):** بطاقة في لوحة المحرّر تعرض النص العربي كما سيظهر في اللعبة بعرض صندوق **30 / 45 / 60** حرفاً، بوضعين: **مُشكَّل مسبقاً (PreShaped)** كما تعرضه المحركات التي لا تشكّل الحروف، أو **منطقي (Logical)** للمحركات التي تشكّلها بنفسها، مع تنبيه عند تجاوز عرض الصندوق.
- **بوابة جودة ما قبل البناء (v1.5.0):** بطاقة في صفحة «الحزم» تفحص المشروع في أربع فئات: **أخطاء الرموز والتعارضات** (تمنع البناء)، **مخالفات المعجم اليدوي**، **الأسطر غير المترجمة**، و**تنبيهات الطول** — مع تحذيرات داخل نافذة التأكيد قبل التثبيت المباشر في اللعبة، ومرشّح `length` في المحرّر.
- **تبادل المعجم والتصحيحات الخفيفة (v1.5.0):** تصدير/استيراد المعجم بصيغة JSON أو CSV، وتصدير السطور المعتمدة كملف تصحيح صغير `.locara-patch.json` يمكن مشاركته واستيراده مع معاينة قبل التطبيق. تُحفظ السطور المستوردة افتراضياً بحالة **مستوردة (imported)** للمراجعة، مع خانة اختيارية لاعتمادها مباشرة.
- **تحديث ذاتي موثّق (v1.5.0):** عند توفر إصدار جديد يمكنك تنزيل `Locara-windows-x64.zip` وتثبيته من داخل التطبيق بعد التحقق من بصمة SHA-256 ثم إعادة التشغيل تلقائياً. يبقى رابط صفحة الإصدار على GitHub متاحاً دائماً للتحديث اليدوي.
- **اختيار فئات النصوص للتعريب (v1.6.0):** مصنّف محلي فوري بدون أي استهلاك توكنز يوزّع نصوص اللعبة على 4 فئات (**القصة والحوارات**، **القوائم والإعدادات**، **المهام والعناصر**، **نصوص عامة**)، مع اختصار «القصة والحوارات فقط» لإبقاء القوائم بالإنجليزية، وفلتر فئة داخل المحرّر، ومواءمة تلقائية في بوابة الجودة قبل البناء.
- **حقن التعريب في فتحة لغة ثانية داخل اللعبة (v1.6.0):** عند وجود لغات أخرى في اللعبة، يمكنك حقن التعريب في فتحة لغة ثانية (مثل الألمانية أو الروسية أو الفرنسية) لتبقى ملفات الإنجليزية الأصلية سليمة 100% دون تعديل — مع استبدال النصوص غير المترجمة بإنجليزية نظيفة تلقائياً، عبر ملفات اللغات المفتوحة وUnity (`I2` و`.bundle`) وUnreal (`.locres`/`.pak`) وGodot (`.translation`) وبنسخة احتياطية موثّقة ببصمة SHA-256.
- **إصلاحات الدقة والأمان وتحسين تجربة المحرّر (v1.6.1):** حماية الملفات المحايدة/غير القابلة للتوجيه عند البناء في فتحة لغة ثانية مع ملخص واضح للملفات المتجاوَزة وتلميح التغطية الجزئية، إصلاح حساسية ترتيب الملفات داخل أرشيفات ZIP، توحيد فلاتر المحرّر مع تقدير التكلفة والترجمة والتصدير، توضيح نصوص بوابة الجودة قبل البناء، رفع دقة مصنّف فئات النصوص المحلية (خيارات الواجهة والاختصارات الشائعة والحوارات القصيرة)، وتسريع الكتابة والتنقّل في المحرّر مع ترقيم دقيق للصفحات وزر مسح الفلاتر.
- **الاختصار الآلي لطول الواجهة وصقل واجهة الاستوديو (v1.6.2):** إضافة زر «اختصار بالبوت» في بوابة الجاهزية وبانر المحرّر لمعالجة تحذيرات طول أزرار وعناوين الواجهة تلقائياً (مع خيار اختصار **الفيض الحرج فقط** لتوفير التوكنز أو الكل، وحماية صارمة تمنع حفظ أي نص أطول أو كسر الرموز)، مع وقاية استباقية أثناء الترجمة الأولى عبر تمرير `maxChars` وتوجيه حالات الفيض للمدقق تلقائياً، إلى جانب تنظيم أنحف للشريط العلوي وغرفة البوتات (طيّ تلقائي أثناء التشغيل) ولوحة التحرير (أزرار الاعتماد المباشر وتبويب المعاينة/السياق) وصفحة التثبيت.
- **غرفة البوتات الذكية الجيل الثاني وتحصين النواة (v1.7.0):** إعادة هيكلة النواة في مجلدات مجالية منظّمة مع استعادة معاملاتية موثّقة للتثبيت المباشر وتحسينات أداء للمشاريع الضخمة (`json_each`، فهرس `units_path`، وتدفق الحزم). وتُضيف **غرفة البوتات v2** بطاقة عالم اللعبة المستمرة مع وضع مخاطبة اللاعب (مذكر / مؤنث / محايد)، وحارس جودة محلي فوري (`BotQualityGuard`)، وذاكرة ترجمة حية واعية بالسياق والمتحدث، ودعم التخزين المؤقت لمطالبات Anthropic وحساب تكلفة وتوفير الكاش لحظياً مع دعم آمن لنماذج التفكير (`o1`/`o3`/`o4`/`gpt-5`/`deepseek-reasoner`)، وإنقاذ الدفعات الجزئية، وزر **الإيقاف المؤقت الآمن** بعد إتمام الدفعة الجارية، وأزرار **استكشاف العالم مسبقاً** و**تجربة عينة حقيقية بالبوتات**، وإمكانية تصفح المحرّر للقراءة فقط أثناء تشغيل البوتات مع فلتر `bot-notes` وتطبيق مقترحات المدقق السليمة وإعادة المحاولة بالذكاء.
- **إصلاحات خطوط Unity TextMeshPro المنقسمة وذكاء ملفات اللغات (v1.7.1):** دعم ترقيع خطوط TextMeshPro المنقسمة بين `resources.assets` و`sharedassets*.assets` (Unity 2021+ / TMP 3.0 و3.2) مع تصفير جداول الرسوم القديمة (`m_GlyphTable` / `m_CharacterTable` / `m_GlyphPairAdjustmentRecords`) وتفعيل الأطلس المتعدد لمنع المربعات وتداخل الحروف، إلى جانب اكتشاف تلقائي لملف الإنجليزية المحايد الاسم (مثل `sample.txt`) داخل مجلدات اللغات لاستبعاد بقية اللغات وتوفير التكلفة، مع دعم توجيهه مباشرةً إلى **فتحة لغة مستهدفة واحدة** في المرحلة 4.
- **تصميم واجهة Locara Atlas v2 والهوية البصرية الجديدة (v1.8.0):** إعادة تصميم شاملة لواجهة سطح المكتب بإطار Windows 11 عصري متجاوب (`940px–1920px`) وشريط علوي موحّد مع شريط تقدّم علوي RTL (`2px`) ونقاط حالة حيّة للمراحل (`6px`)، وأيقونة وهوية بصرية جديدة (تيراكوتا وغسق) بجميع الأحجام القياسية (`16`–`256px`)، مع لوحة ألوان مصقولة للقوائم المنسدلة والمنبثقة في الوضعين الداكن والفاتح، وتوحيد اختصارات المراحل (`Ctrl+0` و`Ctrl+1..4`)، وتحسينات RTL شاملة لـ `CheckBox` وأسهم التقليب ووضع التركيز في المحرّر ومعاينة عينات الملفات.

---

## البناء من المصدر

يتطلب البناء [.NET 10 SDK](global.json) على نظام Windows.

</div>

```powershell
dotnet build -c Release -p:RestoreLockedMode=true
dotnet test -c Release --no-build
powershell -ExecutionPolicy Bypass -File scripts/Publish-Windows.ps1
```

لتشغيل أداة سطر الأوامر:

```powershell
dotnet run --project src/Locara.Cli -- --help
```

<div dir="rtl">

---

## التوثيق والترخيص

- [docs/Windows-Release.md](docs/Windows-Release.md) — دليل الاستخدام على Windows
- [ARCHITECTURE.md](ARCHITECTURE.md) — نظرة تقنية على بنية المشروع للمطوّرين
- [THIRD-PARTY-LICENSES.txt](THIRD-PARTY-LICENSES.txt) — تراخيص المكتبات والخطوط المدمجة

المشروع مرخّص تحت رخصة [MIT](LICENSE).

</div>

---

**English:** Locara is a local-first Windows desktop app and CLI for translating PC games into Arabic. It supports Unity, Unreal Engine 4/5 (including AES-256 encrypted `.pak` files when a key is provided), Godot 3/4, Ren’Py, RPG Maker, GameMaker (external files plus `data.win` / `game.unx` / `game.ios` `STRG` strings), and standard text/archive formats, with built-in Arabic shaping, font injection, bring-your-own-key AI translation, and SHA-256 verified backup/restore. v1.6.0 adds zero-token selective content categories (e.g., translate Dialogue & Subtitles only while keeping menus in English) and non-destructive target language slot injection (inject Arabic into a secondary game language slot such as German or Russian while keeping English 100% untouched, with clean English fallback for untranslated files/keys). v1.6.1 hardens target-slot safety and ZIP archive build ordering, refines local content-category classification accuracy, unifies editor scope filtering and QA gate wording, and polishes editor typing responsiveness, pagination, and UX. v1.6.2 declutters the desktop workspace (slimmer command bar, auto-collapsing Stage 2 launch setup during runs, immediate Stage 3 approve actions with tabbed preview/context, and install-first Stage 4 with smart collapsible QA gate) and adds automated bot-powered UI length shortening (Overflow-only or All with strict shorter-text and token safety guards) plus proactive `maxChars` hints and Overflow QA routing during initial translation. See [ARCHITECTURE.md](ARCHITECTURE.md) for developer documentation.

**v1.7.0 highlights:** Modularizes `Locara.Core` into domain subdirectories, hardens transactional in-place installation recovery and large-project scalability (`json_each`, `units_path`, `CompiledGlossary`, `BuildDbSnapshot`), and introduces **Bot Studio v2** — persistent World Brief & Player Gender/Address mode, zero-cost local `BotQualityGuard`, speaker-aware `LiveTranslationMemory`, Anthropic ephemeral prompt caching with live cost/cache telemetry, reasoning-model temperature guards, partial-batch salvage, graceful pause-after-batch, pre-run Lore Scout, real-bot Sample Preview, read-only Editor browsing during active runs, and Editor `bot-notes` resolution & mixed-status AI retry.

**v1.7.1 highlights:** Adds split Unity TextMeshPro Arabic font patching across `resources.assets` + `sharedassets*.assets` (Unity 2021+ TMP 3.0 & Unity 6 TMP 3.2) with stale pre-baked glyph/character/kerning table clearing and multi-atlas enablement to prevent tofu boxes and glyph-index collisions, improves implicit English template detection in explicit localization directories (auto-excluding both locale-named and non-English-content sibling files), and enables Stage 4 Target Language Slot discovery & routing from neutral English template files into a single chosen sibling language slot (`460` xUnit tests).

**v1.8.0 highlights:** Introduces the **Locara Atlas v2** desktop studio UI redesign — frameless Windows 11 `WindowChrome` with DPI-aware maximized bounds and rounded corners, responsive `940px–1920px` top navigation bar with a `2px` RTL approval hairline and `6px` stage status dots, new multi-resolution terracotta & dusk brand icon (`16–256px`), refined Dark/Light theme contrast and floating menu/dropdown palettes, aligned stage shortcuts (`Ctrl+0` / `Ctrl+1..4`), and comprehensive RTL & editor focus-mode polish (`460` xUnit tests).
