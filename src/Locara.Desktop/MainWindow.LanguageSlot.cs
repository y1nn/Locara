using System.Windows;
using System.Windows.Controls;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private bool updatingTargetLanguageSlot;
    private IReadOnlyList<TargetLanguageSlot> currentTargetLanguageSlots = [TargetLanguageSlot.DefaultOriginal];

    private void ResetTargetLanguageSlotUi()
    {
        currentTargetLanguageSlots = [TargetLanguageSlot.DefaultOriginal];
        if (TargetLanguageSlotBorder != null)
            TargetLanguageSlotBorder.Visibility = Visibility.Collapsed;
    }

    private void PopulateTargetLanguageSlotSelector(IReadOnlyList<TargetLanguageSlot>? slots, string savedSlot)
    {
        if (TargetLanguageSlotBorder == null || TargetLanguageSlotSelector == null) return;
        currentTargetLanguageSlots = slots is { Count: > 0 } ? slots : [TargetLanguageSlot.DefaultOriginal];
        var resolution = ProjectService.ResolveTargetLanguageSlot(currentTargetLanguageSlots, savedSlot);

        if (currentTargetLanguageSlots.Count <= 1 && !resolution.SavedSlotUnavailable)
        {
            TargetLanguageSlotBorder.Visibility = Visibility.Collapsed;
            return;
        }

        TargetLanguageSlotBorder.Visibility = Visibility.Visible;
        updatingTargetLanguageSlot = true;
        try
        {
            TargetLanguageSlotSelector.ItemsSource = currentTargetLanguageSlots;
            // Leave the default entry selectable so it can clear an unavailable saved preference.
            TargetLanguageSlotSelector.SelectedItem = resolution.SavedSlotUnavailable ? null : resolution.EffectiveSlot;
        }
        finally { updatingTargetLanguageSlot = false; }

        if (resolution.SavedSlotUnavailable && TargetLanguageSlotHint != null)
            TargetLanguageSlotHint.Text =
                $"فتحة اللغة المحفوظة «{resolution.SavedSlot}» غير متاحة في المصدر أو الحزمة الحالية. يستخدم البناء اللغة الإنجليزية الأصلية (الوضع الافتراضي) حتى تختار فتحة متاحة أو تختار الوضع الافتراضي لإعادة الضبط.";
        else
            UpdateTargetLanguageSlotHint(resolution.EffectiveSlot);
    }

    private void UpdateTargetLanguageSlotHint(TargetLanguageSlot? slot)
    {
        if (TargetLanguageSlotHint == null) return;
        if (slot == null || slot.IsDefault)
        {
            TargetLanguageSlotHint.Text =
                "الوضع الافتراضي: يستبدل التعريب ملفات اللغة الإنجليزية الأصلية مع حفظ نسخة احتياطية كاملة للاستعادة بضغطة واحدة.";
        }
        else
        {
            string hint =
                $"تبقى اللغة الإنجليزية سليمة 100% دون تعديل — يُحقن التعريب في «{slot.DisplayLabel}»؛ اختر هذه اللغة من إعدادات اللعبة لتظهر العربية.";
            if (slot.TotalActiveResourceCount > 0 && slot.MatchedResourceCount < slot.TotalActiveResourceCount)
            {
                hint += $"\nيغطي {slot.MatchedResourceCount:N0} من {slot.TotalActiveResourceCount:N0} ملفات نشطة — الملفات المشتركة بدون مسار لغة مقابل ستُستثنى تلقائياً لحماية الأصل.";
            }
            TargetLanguageSlotHint.Text = hint;
        }
    }

    private void SelectTargetLanguageSlot(object sender, SelectionChangedEventArgs e)
    {
        if (updatingTargetLanguageSlot || projectPath == null) return;
        if (TargetLanguageSlotSelector?.SelectedItem is not TargetLanguageSlot slot) return;

        try
        {
            using var project = new ProjectStore(projectPath);
            new ProjectSettings(project).TargetLanguageSlot = slot.LocaleCode;
            PopulateTargetLanguageSlotSelector(currentTargetLanguageSlots, slot.LocaleCode);
            Status.Text = slot.IsDefault
                ? "سيستبدل البناء ملفات اللغة الإنجليزية الأصلية (الوضع الافتراضي)."
                : $"سيُحقن التعريب في فتحة لغة «{slot.DisplayLabel}» مع إبقاء الإنجليزية الأصلية سليمة.";
        }
        catch (Exception error)
        {
            Status.Text = error.Message;
        }
    }
}
