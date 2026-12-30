using System.Windows;
using System.Windows.Controls;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private bool updatingTargetLanguageSlot;
    private IReadOnlyList<TargetLanguageSlot> currentTargetLanguageSlots = [TargetLanguageSlot.DefaultOriginal];

    private static string InstalledLanguageName(string? locale) =>
        StudioCardFormatting.FormatInstalledLanguageName(locale, English);

    private static bool IsInstallLanguageChange(string? installedLocale, string selectedLocale) =>
        StudioCardFormatting.IsInstallLanguageChange(installedLocale, selectedLocale);

    private void ResetTargetLanguageSlotUi()
    {
        currentTargetLanguageSlots = [TargetLanguageSlot.DefaultOriginal];
        updatingTargetLanguageSlot = true;
        try
        {
            if (TargetLanguageSlotSelector != null)
            {
                TargetLanguageSlotSelector.IsEnabled = false;
                TargetLanguageSlotSelector.ItemsSource = null;
            }
            if (TargetLanguageSlotHint != null) TargetLanguageSlotHint.Text =
                L("افتح مشروعًا وافحص ملفات اللعبة لعرض اللغات المتاحة.", "Open a project and scan the game files to see available languages.");
        }
        finally { updatingTargetLanguageSlot = false; }
    }

    private void PopulateTargetLanguageSlotSelector(IReadOnlyList<TargetLanguageSlot>? slots, string savedSlot)
    {
        if (TargetLanguageSlotBorder == null || TargetLanguageSlotSelector == null) return;
        currentTargetLanguageSlots = slots is { Count: > 0 } ? slots : [TargetLanguageSlot.DefaultOriginal];
        currentTargetLanguageSlots = currentTargetLanguageSlots.Select(slot => slot with
        {
            DisplayLabel = PlayerLanguageWindow.NameFor(slot.LocaleCode)
        }).ToArray();
        var resolution = ProjectService.ResolveTargetLanguageSlot(currentTargetLanguageSlots, savedSlot);

        TargetLanguageSlotSelector.IsEnabled = currentTargetLanguageSlots.Count > 1 || resolution.SavedSlotUnavailable;
        updatingTargetLanguageSlot = true;
        try
        {
            TargetLanguageSlotSelector.ItemsSource = currentTargetLanguageSlots;
            // Leave the default entry selectable so it can clear an unavailable saved preference.
            TargetLanguageSlotSelector.SelectedItem = resolution.SavedSlotUnavailable ? null
                : currentTargetLanguageSlots.First(slot => slot.LocaleCode == resolution.EffectiveSlot.LocaleCode);
        }
        finally { updatingTargetLanguageSlot = false; }

        if (resolution.SavedSlotUnavailable && TargetLanguageSlotHint != null)
            TargetLanguageSlotHint.Text =
                L($"اللغة المحفوظة «{resolution.SavedSlot}» غير متاحة. اختر لغة متاحة قبل التثبيت، ويمكنك اختيار اللغة الأصلية.",
                    $"Saved language {resolution.SavedSlot} is unavailable. Before installing, choose an available language, including the original if desired.");
        else
            UpdateTargetLanguageSlotHint(resolution.EffectiveSlot);
    }

    private void UpdateTargetLanguageSlotHint(TargetLanguageSlot? slot)
    {
        if (TargetLanguageSlotHint == null) return;
        TargetLanguageSlotHint.Text = StudioCardFormatting.FormatTargetLanguageSlotHint(
            slot, currentTargetLanguageSlots.Count, English);
    }

    private void SelectTargetLanguageSlot(object sender, SelectionChangedEventArgs e)
    {
        if (updatingTargetLanguageSlot || projectPath == null) return;
        if (TargetLanguageSlotSelector?.SelectedItem is not TargetLanguageSlot slot) return;

        try
        {
            using var project = new ProjectStore(projectPath);
            new ProjectSettings(project).TargetLanguageSlot = slot.LocaleCode;
            UpdateTargetLanguageSlotHint(slot);
            RefreshDirectInstallStatus();
            Notify(L($"حُفظ اختيار «{slot.DisplayLabel}». لم تتغير ملفات اللعبة.",
                $"Saved {slot.DisplayLabel}. Game files are unchanged."));
        }
        catch (Exception error)
        {
            RefreshDirectInstallStatus();
            Notify(StudioStrings.Error(error), NoticeKind.Error);
        }
    }
}
