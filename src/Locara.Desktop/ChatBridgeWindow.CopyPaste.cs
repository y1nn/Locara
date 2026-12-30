using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Locara.Core;

namespace Locara.Desktop;

internal sealed partial class ChatBridgeWindow
{
    private void BuildCopyPasteRoot()
    {
        copyPasteRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        copyPasteRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        copyPasteRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        copyPasteRoot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        batchSizeBox.Items.Add(new ComboBoxItem { Content = StudioStrings.L("20 نصاً / دفعة", "20 lines per batch"), Tag = "20" });
        batchSizeBox.Items.Add(new ComboBoxItem { Content = StudioStrings.L("40 نصاً / دفعة", "40 lines per batch"), Tag = "40" });
        batchSizeBox.Items.Add(new ComboBoxItem { Content = StudioStrings.L("60 نصاً / دفعة", "60 lines"), Tag = "60" });
        batchSizeBox.Items.Add(new ComboBoxItem { Content = StudioStrings.L("100 نص / دفعة", "100 lines per batch"), Tag = "100" });
        batchSizeBox.Items.Add(new ComboBoxItem { Content = StudioStrings.L("200 نص / دفعة", "200 lines per batch"), Tag = "200" });
        batchSizeBox.SelectedValue = "40";
        batchSizeBox.SelectionChanged += async (_, _) => await LoadCurrentBatchAsync();

        var topBar = CreateSubtleTopBar(summaryText, batchSizeBox);
        Grid.SetRow(topBar, 0);
        copyPasteRoot.Children.Add(topBar);

        promptBox.SetResourceReference(TextBox.FontFamilyProperty, "MonoFont");
        copyBtn.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        copyBtn.Padding = new Thickness(12, 5, 12, 5);
        copyBtn.Margin = new Thickness(0, 0, 6, 0);
        copyBtn.Click += CopyPromptClick;
        refreshBtn.SetResourceReference(StyleProperty, "GhostButtonStyle");
        refreshBtn.Padding = new Thickness(10, 5, 10, 5);
        refreshBtn.Margin = new Thickness(0, 0, 10, 0);
        refreshBtn.Click += async (_, _) => await LoadCurrentBatchAsync(refresh: true);
        copyStatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");

        var step1Header = new WrapPanel { Margin = new Thickness(0, 0, 0, 6), VerticalAlignment = VerticalAlignment.Center };
        step1Header.Children.Add(new TextBlock { Text = StudioStrings.L("1. الطلب الجاهز للنسخ:", "1. Copy the request"), FontSize = 12.5, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        step1Header.Children.Add(copyBtn);
        step1Header.Children.Add(refreshBtn);
        step1Header.Children.Add(copyStatusText);

        var step1Panel = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        step1Panel.Children.Add(step1Header);
        step1Panel.Children.Add(promptBox);
        Grid.SetRow(step1Panel, 1);
        copyPasteRoot.Children.Add(step1Panel);

        replyBox.SetResourceReference(TextBox.FontFamilyProperty, "MonoFont");
        pasteBtn.Padding = new Thickness(11, 5, 11, 5);
        pasteBtn.Margin = new Thickness(0, 0, 6, 0);
        pasteBtn.Click += PasteReplyClick;
        parseBtn.Padding = new Thickness(11, 5, 11, 5);
        parseBtn.Margin = new Thickness(0, 0, 6, 0);
        parseBtn.Click += async (_, _) => await ParseCurrentReplyAsync();
        clearBtn.SetResourceReference(StyleProperty, "GhostButtonStyle");
        clearBtn.Padding = new Thickness(9, 5, 9, 5);
        clearBtn.Margin = new Thickness(0);
        clearBtn.Click += (_, _) =>
        {
            replyBox.Clear();
            currentParse = null;
            previewGrid.ItemsSource = null;
            SyncPrimaryActionState();
            parseStatusText.Text = StudioStrings.L("الصق ردّ JSON من ChatGPT أو Claude أو Antigravity ثم افحصه.", "Paste the JSON reply from ChatGPT, Claude or Antigravity and check it.");
            parseStatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        };

        var step2Header = new WrapPanel { Margin = new Thickness(0, 0, 0, 6), VerticalAlignment = VerticalAlignment.Center };
        step2Header.Children.Add(new TextBlock { Text = StudioStrings.L("2. الصق ردّ النموذج (JSON):", "2. Paste the model reply (JSON)"), FontSize = 12.5, FontWeight = FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        step2Header.Children.Add(pasteBtn);
        step2Header.Children.Add(parseBtn);
        step2Header.Children.Add(clearBtn);

        var step2Panel = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        step2Panel.Children.Add(step2Header);
        step2Panel.Children.Add(replyBox);
        Grid.SetRow(step2Panel, 2);
        copyPasteRoot.Children.Add(step2Panel);

        var step3Grid = new Grid();
        step3Grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        step3Grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        parseStatusText.Margin = new Thickness(0, 0, 0, 6);
        Grid.SetRow(parseStatusText, 0);
        step3Grid.Children.Add(parseStatusText);
        Grid.SetRow(previewGrid, 1);
        step3Grid.Children.Add(previewGrid);
        Grid.SetRow(step3Grid, 3);
        copyPasteRoot.Children.Add(step3Grid);
    }

    private int SelectedBatchSize =>
        ChatBridgeViewLogic.ClampCopyPasteBatchSize(batchSizeBox.SelectedValue as string);

    private async Task LoadCurrentBatchAsync(ChatBridgeUnitFilter? initialFilter = null, bool refresh = false)
    {
        SetBusy(true);
        var size = SelectedBatchSize;
        var filter = initialFilter ?? SelectedUnitFilter;
        Task<ChatBridgeBatch> LoadAsync(ChatBridgeUnitFilter requested) => Task.Run(() =>
        {
            using var store = new ProjectStore(projectPath);
            return session.Next(store, requested, size, refresh);
        });
        currentBatch = null;
        currentParse = null;
        promptBox.Clear();
        try
        {
            currentBatch = await LoadAsync(filter);
            RefreshScopeCountsAndLabels(initialFilter);
            if (SelectedUnitFilter != filter) currentBatch = await LoadAsync(SelectedUnitFilter);
            previewGrid.ItemsSource = null;
            replyBox.Clear();
            copyStatusText.Text = "";
            SyncPrimaryActionState();

            if (currentBatch.Entries.Count == 0)
            {
                promptBox.Text = "";
                copyBtn.IsEnabled = false;
                pasteBtn.IsEnabled = false;
                parseBtn.IsEnabled = false;
                string emptyMsg = DescribeZeroUnitsMessage();
                summaryText.Text = emptyMsg;
                parseStatusText.Text = TotalSavedCount > 0
                    ? (StudioStrings.English ? $"Saved {TotalSavedCount:N0} translations this session." : $"تم حفظ {TotalSavedCount:N0} ترجمة في هذه الجلسة.")
                    : emptyMsg;
                parseStatusText.SetResourceReference(TextBlock.ForegroundProperty, lastCounts.Total == 0 ? "WarningFg" : "TextSecondary");
                return;
            }

            copyBtn.IsEnabled = true;
            pasteBtn.IsEnabled = true;
            parseBtn.IsEnabled = true;
            promptBox.Text = currentBatch.PromptText;
            summaryText.Text = ChatBridgeViewLogic.FormatCopyPasteBatchSummary(currentBatch, TotalSavedCount, StudioStrings.English);
            parseStatusText.Text = StudioStrings.L("انسخ الطلب من الخطوة 1، الصقه في اشتراكك (ChatGPT / Claude / Antigravity)، ثم الصق ردّ JSON هنا.", "Copy the request above into your chat, then paste the JSON reply here.");
            parseStatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        }
        catch (Exception error)
        {
            HadSkippedRows = true;
            parseStatusText.Text = StudioStrings.Error(error);
            parseStatusText.SetResourceReference(TextBlock.ForegroundProperty, "DangerFg");
        }
        finally { SetBusy(false); }
    }

    private void CopyPromptClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(promptBox.Text)) return;
        try
        {
            Clipboard.SetText(promptBox.Text);
            copyStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessFg");
            copyStatusText.Text = StudioStrings.L("تم النسخ ✓ — الصقه في محادثة اشتراكك", "Copied ✓ Paste into your chat.");
        }
        catch (ExternalException)
        {
            copyStatusText.SetResourceReference(TextBlock.ForegroundProperty, "WarningFg");
            copyStatusText.Text = StudioStrings.L("تعذّر فتح الحافظة — انسخ النص يدوياً (Ctrl+C).", "Clipboard unavailable. Copy manually with Ctrl+C.");
        }
    }

    private async void PasteReplyClick(object sender, RoutedEventArgs e)
    {
        try
        {
            string text = Clipboard.GetText();
            if (string.IsNullOrWhiteSpace(text))
            {
                parseStatusText.Text = StudioStrings.L("الحافظة فارغة.", "Clipboard is empty.");
                parseStatusText.SetResourceReference(TextBlock.ForegroundProperty, "WarningFg");
                return;
            }
            replyBox.Text = text;
            await ParseCurrentReplyAsync();
        }
        catch (ExternalException)
        {
            parseStatusText.Text = StudioStrings.L("تعذّر قراءة الحافظة — الصق الرد يدوياً (Ctrl+V).", "Cannot read clipboard. Paste manually with Ctrl+V.");
            parseStatusText.SetResourceReference(TextBlock.ForegroundProperty, "WarningFg");
        }
    }

    private async Task ParseCurrentReplyAsync()
    {
        if (currentBatch == null || currentBatch.Entries.Count == 0) return;
        var batch = currentBatch;
        string reply = replyBox.Text;
        SetBusy(true);
        currentParse = null;
        try
        {
            currentParse = await Task.Run(() =>
            {
                using var store = new ProjectStore(projectPath);
                return ChatBridge.ParseReply(batch, reply, engine, store.Glossary());
            });
            if (!currentParse.IsValid)
            {
                previewGrid.ItemsSource = null;
                SyncPrimaryActionState();
                var invalidStatus = ChatBridgeViewLogic.FormatCopyPasteParseStatus(currentParse, batch.Entries.Count, StudioStrings.English, StudioStrings.Diagnostic);
                parseStatusText.Text = invalidStatus.Text;
                parseStatusText.SetResourceReference(TextBlock.ForegroundProperty, invalidStatus.BrushKey);
                return;
            }

            previewGrid.ItemsSource = currentParse.Items.Select(i => new PreviewRowView(i)).ToList();
            SyncPrimaryActionState();

            var status = ChatBridgeViewLogic.FormatCopyPasteParseStatus(currentParse, batch.Entries.Count, StudioStrings.English, StudioStrings.Diagnostic);
            parseStatusText.Text = status.Text;
            parseStatusText.SetResourceReference(TextBlock.ForegroundProperty, status.BrushKey);
        }
        catch (Exception error)
        {
            HadSkippedRows = true;
            SyncPrimaryActionState();
            parseStatusText.Text = StudioStrings.Error(error);
            parseStatusText.SetResourceReference(TextBlock.ForegroundProperty, "DangerFg");
        }
        finally { SetBusy(false); }
    }

    private async Task ApplyCopyPasteAndAdvanceAsync()
    {
        if (currentParse is not { IsValid: true } parsed) return;
        if (!ConfirmApprovedChanges(parsed.Items)) return;
        bool approve = autoApproveCheck.IsChecked == true;
        SetBusy(true);
        try
        {
            var applied = await Task.Run(() =>
            {
                using var store = new ProjectStore(projectPath);
                return session.Apply(store, parsed, approve);
            });
            if (applied.AppliedCount == 0)
            {
                HadSkippedRows = true;
                parseStatusText.Text = StudioStrings.L("لم تُحفظ أي ترجمة. حدّث الدفعة لمراجعة الأسطر المتغيّرة.", "Nothing saved. Refresh the batch to review changed lines.");
                parseStatusText.SetResourceReference(TextBlock.ForegroundProperty, "WarningFg");
                return;
            }

            TotalSavedCount += applied.AppliedCount;
            AllNewlyApprovedPairs.AddRange(applied.NewlyApprovedPairs);
            await LoadCurrentBatchAsync();
            if (currentBatch == null) return;
            bool partial = RunOutcome.HasImportWarnings(applied.AppliedCount, applied.SkippedStaleCount + applied.SkippedTokenErrorCount,
                parsed.MissingWireIds.Count, parsed.Items.Count(item => item.HasAnyWarning));
            HadSkippedRows |= partial;
            var status = ChatBridgeViewLogic.FormatCopyPasteApplyStatus(
                applied.AppliedCount,
                applied.SkippedStaleCount,
                hasNextBatch: currentBatch.Entries.Count > 0,
                partial: partial,
                english: StudioStrings.English);
            copyStatusText.SetResourceReference(TextBlock.ForegroundProperty, status.BrushKey);
            copyStatusText.Text = status.Text;
        }
        catch (Exception error)
        {
            HadSkippedRows = true;
            parseStatusText.Text = StudioStrings.Error(error);
            parseStatusText.SetResourceReference(TextBlock.ForegroundProperty, "DangerFg");
        }
        finally { SetBusy(false); }
    }
}
