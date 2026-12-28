using Locara.Core;

namespace Locara.Desktop;

internal sealed record RecentProjectFormatting(string SourceDisplay, string EngineBadge, double ProgressPercent, string StatsText);

internal static class StudioViewFormatting
{
    public static RecentProjectFormatting FormatRecentProject(RecentProjectSummary s, bool english)
    {
        string src = !string.IsNullOrWhiteSpace(s.Source) ? s.Source : s.Path;
        string badge = !string.IsNullOrWhiteSpace(s.Engine) ? s.Engine.ToUpperInvariant() : (english ? "Project" : "مشروع");
        double pct = s.TotalUnits > 0 ? s.CompletedUnits * 100.0 / s.TotalUnits : 0;
        string stats = english
            ? !s.Exists ? "Folder unavailable"
                : s.TotalUnits == 0 ? "Awaiting scan"
                : $"{s.CompletedUnits:N0} / {s.TotalUnits:N0} translated · {s.ApprovedUnits:N0} approved"
            : !s.Exists ? "المجلد غير متاح حالياً"
                : s.TotalUnits == 0 ? "بانتظار فحص النصوص"
                : $"تُرجم {s.CompletedUnits:N0} من {s.TotalUnits:N0} · المعتمد {s.ApprovedUnits:N0}";
        return new(src, badge, pct, stats);
    }

    public static string FormatLoreDetail(string? worldBrief, int botTermCount, bool english) =>
        !string.IsNullOrWhiteSpace(worldBrief) ? worldBrief
            : botTermCount > 0 ? (english ? $"{botTermCount:N0} terms found" : $"اكتشف البوت {botTermCount:N0} مصطلحاً")
            : (english ? "Build the world brief and discover terms" : "يبني بطاقة عالم اللعبة ويكتشف الأسماء والمصطلحات تلقائياً");

    public static string FormatLoreBadge(string? worldBrief, int botTermCount, bool english) =>
        string.IsNullOrWhiteSpace(worldBrief) && botTermCount == 0
            ? (english ? "Waiting" : "في الانتظار")
            : (english ? $"Ready ({botTermCount:N0} terms)" : $"جاهز ({botTermCount:N0} مصطلح)");

    public static string FormatDirectInstallModifiedTitle(int modifiedCount, int totalFiles, bool english) =>
        english
            ? $"Externally changed files · {modifiedCount} of {totalFiles}"
            : $"تغيّرت ملفات اللعبة خارجياً ({modifiedCount} من {totalFiles})";

    public static string FormatDirectInstallModifiedDetail(string destination, bool english) =>
        english
            ? $"{destination}\nAccepting removes the remaining translation and archives originals. Rescan before installing."
            : $"المسار: {destination}\nعند اعتماد التحديث، سيُزال ما تبقّى من التعريب السابق وتُحفظ النسخ الأصلية في أرشيف المشروع. أعد الفحص قبل التثبيت.";

    public static string FormatDirectInstallActiveTitle(int totalFiles, bool english) =>
        english
            ? $"Installed · {totalFiles} files"
            : $"الحالة: التعريب مثبّت دائماً داخل اللعبة ({totalFiles} ملفات)";

    public static string FormatDirectInstallActiveDetail(string localTime, string destination, string summaryLine, bool english) =>
        english
            ? $"Installed {localTime} · Originals backed up in the project.\n{destination}{summaryLine}"
            : $"تاريخ التثبيت: {localTime} · النسخة الاحتياطية الأصلية محفوظة بأمان داخل المشروع.\nالمسار: {destination}{summaryLine}";
}
