using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Locara.Core;
using Microsoft.Win32;

namespace Locara.Desktop;

internal sealed partial class ChatBridgeWindow
{
    private void BuildAgentPackRoot()
    {
        agentPackRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        agentPackRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        agentPackRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        packBatchSizeBox.Items.Add(new ComboBoxItem { Content = StudioStrings.L("100 نص / ملف", "100 lines per file"), Tag = "100" });
        packBatchSizeBox.Items.Add(new ComboBoxItem { Content = StudioStrings.L("150 نصاً / ملف (موصى)", "150 lines per file (recommended)"), Tag = "150" });
        packBatchSizeBox.Items.Add(new ComboBoxItem { Content = StudioStrings.L("200 نص / ملف", "200 lines per file"), Tag = "200" });
        packBatchSizeBox.Items.Add(new ComboBoxItem { Content = StudioStrings.L("300 نص / ملف", "300 lines per file"), Tag = "300" });
        packBatchSizeBox.SelectedValue = "150";
        packBatchSizeBox.SelectionChanged += (_, _) => RefreshAgentPackSummary();

        var topBar = CreateSubtleTopBar(packSummaryText, packBatchSizeBox);
        Grid.SetRow(topBar, 0);
        agentPackRoot.Children.Add(topBar);

        // Step 1 Card: Export Agent Pack
        exportPackBtn.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        exportPackBtn.Padding = new Thickness(12, 6, 12, 6);
        exportPackBtn.Margin = new Thickness(0, 0, 6, 0);
        exportPackBtn.Click += ExportAgentPackClick;

        copyAgentPromptBtn.Padding = new Thickness(11, 6, 11, 6);
        copyAgentPromptBtn.Margin = new Thickness(0, 0, 6, 0);
        copyAgentPromptBtn.Click += CopyAgentPromptClick;

        openPackDirBtn.SetResourceReference(StyleProperty, "GhostButtonStyle");
        openPackDirBtn.Padding = new Thickness(10, 6, 10, 6);
        openPackDirBtn.Margin = new Thickness(0);
        openPackDirBtn.Click += OpenExportedPackDirClick;

        var exportActions = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        exportActions.Children.Add(exportPackBtn);
        exportActions.Children.Add(copyAgentPromptBtn);
        exportActions.Children.Add(openPackDirBtn);

        exportStatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        exportStatusText.Text = StudioStrings.L("تحتوي الحزمة على تعليمات للترجمة بالتسلسل وفاحص اختياري قبل الاستيراد. شغّل python -I validate.py في مجلد الحزمة التي صدّرتها.", "Includes sequential instructions and an optional check. Run python -I validate.py in your exported folder before import.");

        var exportStack = new StackPanel();
        exportStack.Children.Add(new TextBlock { Text = StudioStrings.L("1. تصدير حزمة ملفات للوكيل (Antigravity / Claude Code / Codex / ChatGPT Files)", "1. Export an Agent Pack (Antigravity, Claude Code or Codex)"), TextWrapping = TextWrapping.Wrap, FontSize = 13, FontWeight = FontWeights.Medium });
        exportStack.Children.Add(exportActions);
        exportStack.Children.Add(exportStatusText);

        var exportCard = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 0, 0, 10),
            Child = exportStack
        };
        exportCard.SetResourceReference(Border.BackgroundProperty, "BgSubtle");
        exportCard.SetResourceReference(Border.BorderBrushProperty, "BorderSubtle");
        Grid.SetRow(exportCard, 1);
        agentPackRoot.Children.Add(exportCard);

        // Step 2: Import & Preview Translated Folder
        var importGrid = new Grid();
        importGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        importGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        importGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        pickImportDirBtn.Padding = new Thickness(12, 6, 12, 6);
        pickImportDirBtn.Margin = new Thickness(0, 0, 6, 0);
        pickImportDirBtn.Click += PickAndPreviewPackClick;

        recheckExportedBtn.Padding = new Thickness(12, 6, 12, 6);
        recheckExportedBtn.Margin = new Thickness(0);
        recheckExportedBtn.Click += RecheckExportedPackClick;

        var importHeader = new WrapPanel { Margin = new Thickness(0, 0, 0, 6), VerticalAlignment = VerticalAlignment.Center };
        importHeader.Children.Add(new TextBlock { Text = StudioStrings.L("2. استيراد المجلد بعد انتهاء الوكيل (يدعم الاستيراد الجزئي والتراكمي):", "2. Import agent results (partial and incremental imports supported)"), TextWrapping = TextWrapping.Wrap, FontSize = 13, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        importHeader.Children.Add(pickImportDirBtn);
        importHeader.Children.Add(recheckExportedBtn);
        Grid.SetRow(importHeader, 0);
        importGrid.Children.Add(importHeader);

        packImportStatusText.Text = StudioStrings.L("بعد أن يملأ الوكيل مجلد translated/، اضغط «اختيار وفحص مجلد مترجم…» لمعاينة النتائج وحفظها.", "After the agent fills translated/, choose the translated folder to preview and save results.");
        packImportStatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        packImportStatusText.Margin = new Thickness(0, 0, 0, 6);
        Grid.SetRow(packImportStatusText, 1);
        importGrid.Children.Add(packImportStatusText);

        Grid.SetRow(packPreviewGrid, 2);
        importGrid.Children.Add(packPreviewGrid);

        Grid.SetRow(importGrid, 2);
        agentPackRoot.Children.Add(importGrid);
    }

    private int SelectedPackBatchSize =>
        ChatBridgeViewLogic.ClampPackBatchSize(packBatchSizeBox.SelectedValue as string);

    private void RefreshAgentPackSummary()
    {
        int matchingCount = currentBatch == null ? 0 : session.RemainingCount;
        packSummaryText.Text = ChatBridgeViewLogic.FormatAgentPackSummary(
            matchingCount,
            SelectedPackBatchSize,
            TotalSavedCount,
            DescribeZeroUnitsMessage(),
            StudioStrings.English);
        exportPackBtn.IsEnabled = matchingCount > 0 && !isBusy;
    }

    private async void ExportAgentPackClick(object sender, RoutedEventArgs e)
    {
        if (isBusy) return;
        var picker = new OpenFolderDialog { Title = StudioStrings.L("اختر مجلد تصدير حزمة الوكيل (Agent Pack)", "Choose where to export the Agent Pack") };
        if (picker.ShowDialog(this) != true) return;

        string chosenDir = picker.FolderName;
        int packSize = SelectedPackBatchSize;
        SetBusy(true);
        try
        {
            var result = await Task.Run(() =>
            {
                using var store = new ProjectStore(projectPath);
                string targetDir = Directory.EnumerateFileSystemEntries(chosenDir).Any()
                    ? Path.Combine(chosenDir, "Locara-AgentPack")
                    : chosenDir;
                if (Directory.Exists(targetDir) && Directory.EnumerateFileSystemEntries(targetDir).Any())
                    throw new InvalidOperationException(StudioStrings.L("اختر مجلداً فارغاً لحماية ملفات الحزمة السابقة.", "Choose an empty folder to protect earlier exports."));
                return session.ExportRemaining(store, targetDir, packSize);
            });

            lastExportedPackDir = result.OutputDirectory;
            copyAgentPromptBtn.IsEnabled = true;
            openPackDirBtn.IsEnabled = true;
            recheckExportedBtn.Visibility = Visibility.Visible;
            exportStatusText.Text =
                (StudioStrings.English ? $"Exported {result.TotalUnits:N0} lines in {result.BatchCount:N0} batch files to\n{result.OutputDirectory}" : $"تم التصدير ✓: {result.TotalUnits:N0} نص في {result.BatchCount:N0} ملف دفعة داخل:\n{result.OutputDirectory}");
            exportStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessFg");
        }
        catch (Exception error)
        {
            HadSkippedRows = true;
            exportStatusText.Text = StudioStrings.Error(error);
            exportStatusText.SetResourceReference(TextBlock.ForegroundProperty, "DangerFg");
        }
        finally
        {
            SetBusy(false);
            RefreshAgentPackSummary();
        }
    }

    private void CopyAgentPromptClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(lastExportedPackDir)) return;
        string prompt = ChatBridgeViewLogic.BuildAgentPackPrompt(lastExportedPackDir, StudioStrings.English);
        try
        {
            Clipboard.SetText(prompt);
            exportStatusText.Text = (StudioStrings.English ? $"Instructions copied. Paste into Antigravity, Claude Code or Codex to process\n{lastExportedPackDir}" : $"نُسخ أمر التشغيل للوكيل ✓ — الصقه في Antigravity أو Claude Code أو Codex ليبدأ بمعالجة المجلد:\n{lastExportedPackDir}");
            exportStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessFg");
        }
        catch (ExternalException)
        {
            exportStatusText.Text = (StudioStrings.English ? $"Clipboard unavailable. Ask your agent to read INSTRUCTIONS.md in {lastExportedPackDir}" : $"تعذّر فتح الحافظة — وجّه الوكيل لقراءة INSTRUCTIONS.md داخل: {lastExportedPackDir}");
            exportStatusText.SetResourceReference(TextBlock.ForegroundProperty, "WarningFg");
        }
    }

    private void OpenExportedPackDirClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!Directory.Exists(lastExportedPackDir)) throw new DirectoryNotFoundException();
            Process.Start(new ProcessStartInfo(lastExportedPackDir) { UseShellExecute = true });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            exportStatusText.Text = StudioStrings.L("تعذّر فتح مجلد الحزمة. تحقّق من مساره.", "Cannot open the pack folder. Check its location.");
            exportStatusText.SetResourceReference(TextBlock.ForegroundProperty, "WarningFg");
        }
    }

    private async void PickAndPreviewPackClick(object sender, RoutedEventArgs e)
    {
        if (isBusy) return;
        var picker = new OpenFolderDialog { Title = StudioStrings.L("اختر مجلد حزمة الوكيل المترجم (يحتوي manifest.json و translated/)", "Choose the Agent Pack folder containing manifest.json and translated/") };
        if (!string.IsNullOrWhiteSpace(lastExportedPackDir) && Directory.Exists(lastExportedPackDir))
            picker.InitialDirectory = lastExportedPackDir;
        if (picker.ShowDialog(this) != true) return;
        await PreviewAgentPackFolderAsync(picker.FolderName);
    }

    private async void RecheckExportedPackClick(object sender, RoutedEventArgs e)
    {
        if (isBusy || string.IsNullOrWhiteSpace(lastExportedPackDir)) return;
        await PreviewAgentPackFolderAsync(lastExportedPackDir);
    }

    private async Task PreviewAgentPackFolderAsync(string folderPath)
    {
        SetBusy(true);
        try
        {
            var (preview, rows) = await Task.Run(() =>
            {
                using var store = new ProjectStore(projectPath);
                var data = ChatBridge.PreviewAgentPackImport(store, folderPath);
                return (data, data.Items.Select(i => new PreviewRowView(i)).ToList());
            });

            currentPackPreview = preview;
            lastExportedPackDir = preview.PackDirectory;
            openPackDirBtn.IsEnabled = true;
            copyAgentPromptBtn.IsEnabled = true;
            recheckExportedBtn.Visibility = Visibility.Visible;

            packPreviewGrid.ItemsSource = rows;

            var status = ChatBridgeViewLogic.FormatAgentPackPreviewStatus(preview, StudioStrings.English, StudioStrings.Diagnostic);
            packImportStatusText.Text = status.Text;
            packImportStatusText.SetResourceReference(TextBlock.ForegroundProperty, status.BrushKey);
        }
        catch (Exception error)
        {
            HadSkippedRows = true;
            currentPackPreview = null;
            packPreviewGrid.ItemsSource = null;
            packImportStatusText.Text = StudioStrings.Error(error);
            packImportStatusText.SetResourceReference(TextBlock.ForegroundProperty, "DangerFg");
        }
        finally
        {
            SetBusy(false);
            SyncPrimaryActionState();
        }
    }

    private async Task ApplyAgentPackAsync()
    {
        if (currentPackPreview is not { CanApply: true } preview) return;
        if (!ConfirmApprovedChanges(preview.Items)) return;
        bool autoApprove = autoApproveCheck.IsChecked == true;
        SetBusy(true);
        try
        {
            var result = await Task.Run(() =>
            {
                using var store = new ProjectStore(projectPath);
                var saved = ChatBridge.ApplyAgentPack(store, preview, autoApprove, skipTokenErrors: true);
                session.RecordPackImport(preview.UnitFilter, saved);
                return saved;
            });

            TotalSavedCount += result.AppliedCount;
            if (result.NewlyApprovedPairs.Count > 0)
                AllNewlyApprovedPairs.AddRange(result.NewlyApprovedPairs);

            currentPackPreview = null;
            packPreviewGrid.ItemsSource = null;
            bool partial = RunOutcome.HasImportWarnings(result.AppliedCount,
                result.SkippedTokenErrorCount + result.SkippedStaleCount + preview.StaleOrAlreadyTranslatedCount,
                preview.MissingEntryCount + preview.MissingBatchFiles,
                preview.ParseErrors.Count + preview.GlossaryWarningCount + preview.LengthWarningCount);
            HadSkippedRows |= partial;
            var status = ChatBridgeViewLogic.FormatAgentPackApplyStatus(preview, result, partial, StudioStrings.English);
            packImportStatusText.Text = status.Text;
            packImportStatusText.SetResourceReference(TextBlock.ForegroundProperty, status.BrushKey);

            await LoadCurrentBatchAsync(refresh: true);
        }
        catch (Exception error)
        {
            HadSkippedRows = true;
            packImportStatusText.Text = StudioStrings.Error(error);
            packImportStatusText.SetResourceReference(TextBlock.ForegroundProperty, "DangerFg");
        }
        finally
        {
            SetBusy(false);
            SyncPrimaryActionState();
        }
    }
}
