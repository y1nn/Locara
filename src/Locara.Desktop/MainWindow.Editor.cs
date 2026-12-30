using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private sealed record NeighborRowItem(string Source, string TargetPreview, bool IsCurrent, FlowDirection TargetDirection);

    private int offset;
    private int lastEditorTotalCount;
    private string currentScanVersion = "";
    private EditorCategoryCacheEntry? editorCategoryCache;
    private int editorCategoryCacheGeneration;
    private int editorRequest;
    private readonly SemaphoreSlim editorReads = new(1);
    private Dictionary<string, string> savedTargets = [];
    private string scannedEngine = "";
    private bool settingProject;
    private bool updatingInspector;
    private bool syncingEditorChips;
    private DispatcherTimer? inspectorDebounceTimer;
    private bool editorRunLocked;
    private int editorDraftCount;
    private GridLength transcriptWidth;

    private string ReviewStatus => ReviewFilter.SelectedValue as string ?? "";

    private void ChangeReviewFilter(object sender, SelectionChangedEventArgs e)
    {
        SyncEditorFilterChips(ReviewStatus);
        if (IsLoaded && !settingProject) SearchRows(sender, e);
    }

    private void InvalidateEditorCategoryCache()
    {
        editorCategoryCacheGeneration++;
        editorCategoryCache = null;
    }

    private static bool IsUnitIdSetFilter(string filter) => ProjectStore.IsUnitIdSetFilter(filter);

    private HashSet<string>? CaptureEditorUnitIdFilter(string filter) => filter switch
    {
        "attention" => attentionReasons.Keys.ToHashSet(StringComparer.Ordinal),
        "glossary" => glossaryViolationsById.Keys.ToHashSet(StringComparer.Ordinal),
        "length" => new HashSet<string>(lengthWarningUnitIds, StringComparer.Ordinal),
        "bot-notes" => new HashSet<string>(botNoteUnitIds, StringComparer.Ordinal),
        _ => null
    };

    private static string BuildUnitIdFilterKey(IReadOnlySet<string>? ids) =>
        EditorViewLogic.BuildUnitIdFilterKey(ids);

    private static List<string> SlicePageIds(List<string> matchedIds, int pageOffset, int limit) =>
        EditorViewLogic.SlicePageIds(matchedIds, pageOffset, limit);

    private static EditorPageData ReadEditorPage(ProjectStore project, EditorView view,
        IReadOnlySet<string>? filterUnitIds = null, ContentCategory categoryFilter = ContentCategory.All,
        string idsKey = "") =>
        EditorViewLogic.ReadEditorPage(project, view, filterUnitIds, categoryFilter, idsKey);

    private async Task RefreshRows(bool rememberView = false, bool useCategoryCache = false)
    {
        if (projectPath == null) return;
        string path = projectPath;
        var view = new EditorView(Search.Text, ReviewStatus, offset);
        ContentCategory categoryFilter = ReadEditorCategoryFilter();
        HashSet<string>? filterUnitIds = CaptureEditorUnitIdFilter(view.Filter);
        string idsKey = BuildUnitIdFilterKey(filterUnitIds);

        EditorCategoryCacheEntry? cacheHit = null;
        if (view.Filter != "attention" && useCategoryCache && categoryFilter != ContentCategory.All && editorCategoryCache is { } cached)
        {
            var expectedKey = new EditorCategoryCacheKey(path, currentScanVersion, view.Search, view.Filter, categoryFilter, idsKey);
            if (cached.Key == expectedKey)
                cacheHit = cached;
        }

        if (cacheHit == null)
            InvalidateEditorCategoryCache();
        int cacheGen = editorCategoryCacheGeneration;
        bool saveView = rememberView && work == null && !IsUnitIdSetFilter(view.Filter);
        int request = ++editorRequest;
        Rows.IsEnabled = false;
        InspectorTargetBox.IsEnabled = false;
        if (EditorPrevBtn != null) EditorPrevBtn.IsEnabled = false;
        if (EditorNextBtn != null) EditorNextBtn.IsEnabled = false;
        PageInfo.Text = StudioStrings.L("جارٍ تحميل النصوص…", "Loading lines…");
        await editorReads.WaitAsync();
        try
        {
            if (request != editorRequest) return;
            EditorPageData page;
            WorkflowReview? review = null;
            if (cacheHit != null)
            {
                var pageIds = SlicePageIds(cacheHit.MatchedIds, view.Offset, limit: 100);
                int totalCount = cacheHit.MatchedIds.Count;
                string cachedEngine = cacheHit.Engine;
                string cachedScanVersion = cacheHit.Key.ScanVersion;
                var rows = await Task.Run(() =>
                {
                    using var project = new ProjectStore(path);
                    var hydrated = pageIds.Count == 0 ? [] : project.UnitsByExactIds(pageIds);
                    if (saveView)
                        new ProjectSettings(project).SetEditorViewRaw(JsonSerializer.Serialize(view));
                    return hydrated;
                });
                page = new EditorPageData(rows, totalCount, cachedEngine, cachedScanVersion);
            }
            else
            {
                page = await Task.Run(() =>
                {
                    using var project = new ProjectStore(path);
                    if (view.Filter == "attention")
                    {
                        review = WorkflowReview.Read(project);
                        filterUnitIds = review.Reasons.Keys.ToHashSet(StringComparer.Ordinal);
                        idsKey = BuildUnitIdFilterKey(filterUnitIds);
                    }
                    var data = ReadEditorPage(project, view, filterUnitIds, categoryFilter, idsKey);
                    if (saveView)
                        new ProjectSettings(project).SetEditorViewRaw(JsonSerializer.Serialize(view));
                    return data;
                });
            }
            if (request == editorRequest)
            {
                if (cacheHit == null)
                {
                    if (cacheGen == editorCategoryCacheGeneration && page.CachedCategoryIds != null && page.CategoryCacheKey != null)
                        editorCategoryCache = new EditorCategoryCacheEntry(page.CategoryCacheKey, page.Engine, page.CachedCategoryIds);
                    else
                        editorCategoryCache = null;
                }
                // Never hydrate over a draft typed while a background read was outstanding.
                if (projectPath != path || Rows.Items.OfType<Unit>().Any(row => savedTargets.TryGetValue(row.Id, out var saved) && saved != row.Target))
                {
                    PageInfo.Text = L("احتُفظ بالمسودة الحالية.", "Current draft retained.");
                    return;
                }
                if (review != null) attentionReasons = review.Reasons;
                ApplyEditorPage(page, view.Offset);
            }
        }
        catch (Exception error)
        {
            if (request == editorRequest)
            {
                PageInfo.Text = StudioStrings.L("تعذّر تحميل النصوص.", "Cannot load lines.");
                Notify(StudioStrings.Error(error), NoticeKind.Error);
                if (EditorPrevBtn != null) EditorPrevBtn.IsEnabled = offset > 0;
                if (EditorNextBtn != null) EditorNextBtn.IsEnabled = false;
            }
        }
        finally
        {
            if (request == editorRequest)
            {
                Rows.IsEnabled = true;
                if (work == null && Rows.SelectedItem is Unit) InspectorTargetBox.IsEnabled = true;
            }
            editorReads.Release();
        }
    }

    private void ApplyEditorPage(EditorPageData page, int pageOffset)
    {
        var rows = page.Rows;
        int totalCount = page.TotalCount;
        lastEditorTotalCount = totalCount;
        currentScanVersion = page.ScanVersion;
        Rows.ItemsSource = rows;
        savedTargets = rows.ToDictionary(row => row.Id, row => row.Target);
        scannedEngine = page.Engine;
        EditorUnrealGroups.Visibility = scannedEngine == "unreal" ? Visibility.Visible : Visibility.Collapsed;
        Rows.IsEnabled = true;
        if (totalCount == 0)
            PageInfo.Text = L("لا توجد نصوص مطابقة", "No matching lines");
        else if (rows.Count == 0)
            PageInfo.Text = (StudioStrings.English ? $"No rows on this page ({totalCount:N0} total)" : $"لا توجد صفوف في هذه الصفحة (الإجمالي {totalCount:N0})");
        else
            PageInfo.Text = English ? $"{pageOffset + 1:N0}–{pageOffset + rows.Count:N0} of {totalCount:N0}" : (StudioStrings.English ? $"Rows {pageOffset + 1:N0}–{pageOffset + rows.Count:N0} of {totalCount:N0}" : $"الصفوف {pageOffset + 1:N0}–{pageOffset + rows.Count:N0} من {totalCount:N0}");
        if (EditorPrevBtn != null)
            EditorPrevBtn.IsEnabled = pageOffset > 0;
        if (EditorNextBtn != null)
            EditorNextBtn.IsEnabled = pageOffset + rows.Count < totalCount;
        UpdateEditorClearFiltersVisibility();
        if (rows.Count > 0 && Rows.SelectedItem == null)
            Rows.SelectedIndex = 0;
        else
            PopulateEditorInspector(Rows.SelectedItem as Unit);
    }

    private void UpdateEditorClearFiltersVisibility()
    {
        if (EditorClearFiltersBtn == null) return;
        bool hasFilter = !string.IsNullOrWhiteSpace(Search?.Text)
            || ReviewStatus.Length > 0
            || ReadEditorCategoryFilter() != ContentCategory.All;
        EditorClearFiltersBtn.Visibility = hasFilter ? Visibility.Visible : Visibility.Collapsed;
    }

    private void EditorSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded) UpdateEditorClearFiltersVisibility();
    }

    private async void ClearEditorFiltersClick(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || projectPath == null || !SaveEdits()) return;
        settingProject = true;
        try
        {
            Search.Clear();
            ReviewFilter.SelectedValue = "";
            SyncEditorFilterChips("");
        }
        finally { settingProject = false; }
        ResetEditorCategoryFilterUi();
        UpdateEditorClearFiltersVisibility();
        offset = 0;
        await RefreshRows(rememberView: true);
    }

    private bool SaveEdits(Unit? selected = null, bool approve = false, bool approvePage = false, bool commit = true,
        IReadOnlySet<Unit>? approveUnits = null)
    {
        if (projectPath == null) return true;
        if (work != null)
            return selected == null && !approve && !approvePage && approveUnits == null;
        if (commit)
        {
            Rows.CommitEdit();
            Rows.CommitEdit();
        }
        var edits = new List<(Unit Unit, bool Approve)>();
        foreach (Unit row in Rows.Items.OfType<Unit>())
        {
            bool approveRow = (row == selected && approve) || (approveUnits?.Contains(row) == true)
                || (approvePage && row.Status != "conflict"
                    && !string.IsNullOrWhiteSpace(row.Target) && Tokens.Validate(row.Source, row.Target, scannedEngine) == "");
            if (row == selected || approveRow || savedTargets.GetValueOrDefault(row.Id) != row.Target)
                edits.Add((row, approveRow));
        }
        if (edits.Count == 0) return true;
        try
        {
            using var project = new ProjectStore(projectPath, commandTimeout: 1);
            project.SavePage(edits);
            InvalidateEditorCategoryCache();
            foreach (var edit in edits) savedTargets[edit.Unit.Id] = edit.Unit.Target;
            var newlyApproved = edits
                .Where(e => e.Approve && e.Unit.Status == "approved" && !string.IsNullOrWhiteSpace(e.Unit.Target))
                .Select(e => (e.Unit.Source, e.Unit.Target))
                .ToList();
            if (newlyApproved.Count > 0)
                RecordApprovedInSharedMemoryBackground(newlyApproved, scannedEngine);
            return true;
        }
        catch (EditConflictException error)
        {
            // Keep every draft on screen. Only this row is reconciled with the database.
            var draft = error.Draft;
            var current = error.Current;
            Rows.SelectedItem = draft;
            Rows.ScrollIntoView(draft);
            if (current == null)
            {
                if (MessageBox.Show(this, StudioStrings.Error(error) + StudioStrings.L("\nهل تريد إسقاط مسودة هذا السطر بعد نسخ ما تحتاجه؟", "\nDiscard this draft after copying what you need?"),
                    StudioStrings.L("السطر لم يعد متاحاً", "Line no longer available"), MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                {
                    var rows = Rows.Items.OfType<Unit>().Where(row => row != draft).ToList();
                    Rows.ItemsSource = rows;
                    savedTargets.Remove(draft.Id);
                    InvalidateEditorCategoryCache();
                }
                return false;
            }
            string message = (StudioStrings.English ? $"{current.Source}\nSaved · {current.Target}\nYour draft · {draft.Target}\nYes keeps your draft for review. No loads the saved text." : $"{current.Source}\nالمحفوظ: {current.Target}\nمسودتك: {draft.Target}\nنعم: احتفظ بمسودتك للمراجعة. لا: استخدم المحفوظ.");
            var choice = MessageBox.Show(this, message, StudioStrings.L("تعديل متزامن", "Concurrent edit"), MessageBoxButton.YesNoCancel);
            if (choice != MessageBoxResult.Cancel)
            {
                savedTargets[current.Id] = current.Target;
                if (choice == MessageBoxResult.Yes) current.Target = draft.Target;
                Rows.ItemsSource = Rows.Items.OfType<Unit>().Select(row => row == draft ? current : row).ToList();
                Rows.SelectedItem = current;
                InvalidateEditorCategoryCache();
            }
        }
        catch (Exception ex) { Notify(StudioStrings.Error(ex), NoticeKind.Error); }
        return false;
    }

    private async void SearchRows(object sender, RoutedEventArgs e)
    {
        if (!SaveEdits()) return;
        offset = 0;
        await RefreshRows(rememberView: true);
    }

    private async void Previous(object sender, RoutedEventArgs e)
    {
        if (!Rows.IsEnabled || offset <= 0 || !SaveEdits()) return;
        offset = Math.Max(0, offset - 100);
        await RefreshRows(rememberView: true, useCategoryCache: true);
    }

    private async void Next(object sender, RoutedEventArgs e)
    {
        if (!Rows.IsEnabled || offset + Rows.Items.Count >= lastEditorTotalCount || !SaveEdits()) return;
        offset += 100;
        await RefreshRows(rememberView: true, useCategoryCache: true);
    }

    private void ApprovePage(object sender, RoutedEventArgs e)
    {
        if (!Rows.IsEnabled || !SaveEdits(approvePage: true)) return;
        UpdateOverview();
        RefreshQaGate();
        _ = RefreshRows();
        Notify(StudioStrings.L("حُفظت تعديلات الصفحة واعتُمدت النصوص السليمة", "Page saved and valid lines approved"), NoticeKind.Success);
    }

    private void ToggleWritingFocus(object sender, RoutedEventArgs e)
    {
        bool focused = FocusWriting.IsChecked == true;
        TranscriptPanel.Visibility = DeskSplitter.Visibility = focused ? Visibility.Collapsed : Visibility.Visible;
        if (focused)
        {
            transcriptWidth = TranscriptColumn.Width;
            TranscriptColumn.Width = new GridLength(0);
            DeskDividerColumn.Width = new GridLength(0);
            InspectorTargetBox.Focus();
        }
        else
        {
            TranscriptColumn.Width = transcriptWidth;
            DeskDividerColumn.Width = new GridLength(10);
        }
    }

    // ==================== SPLIT STUDIO EDITOR INSPECTOR ====================

    private void InspectorSubTabChanged(object sender, RoutedEventArgs e)
    {
        if (InspectorPreviewSubPanel == null || InspectorContextSubPanel == null) return;
        InspectorPreviewSubPanel.Visibility = Visibility.Visible;
        if (SceneContextExpander != null)
            SceneContextExpander.IsExpanded = InspectorTabContext.IsChecked == true;
    }

    private void UpdateEditorAttention()
    {
        if (BotNotesAuditBanner == null) return;
        var kind = EditorViewLogic.ResolveAttentionBanner(
            editorRunLocked,
            ReviewStatus,
            lastGlossaryAudit is { ViolatingUnitCount: > 0 },
            lastQaReport is { LengthWarnings.Count: > 0 },
            botNoteUnitIds.Count > 0,
            editorDraftCount);
        Border? active = kind switch
        {
            EditorAttentionBannerKind.ReadOnlyRun => EditorReadOnlyRunBanner,
            EditorAttentionBannerKind.GlossaryAudit => GlossaryAuditBanner,
            EditorAttentionBannerKind.LengthAudit => LengthAuditBanner,
            EditorAttentionBannerKind.BotNotesAudit => BotNotesAuditBanner,
            EditorAttentionBannerKind.Drafts => DraftsActionPanel,
            _ => null
        };
        foreach (var panel in new[] { EditorReadOnlyRunBanner, GlossaryAuditBanner, LengthAuditBanner, BotNotesAuditBanner, DraftsActionPanel })
            panel.Visibility = panel == active ? Visibility.Visible : Visibility.Collapsed;
    }

    private void EditorFilterChipClick(object sender, RoutedEventArgs e)
    {
        if (syncingEditorChips || sender is not RadioButton { Tag: string filterTag }) return;
        ReviewFilter.SelectedValue = filterTag;
    }

    private void SyncEditorFilterChips(string filter)
    {
        if (EditorChipAll == null) return;
        syncingEditorChips = true;
        try
        {
            EditorChipAttention.IsChecked = filter == "attention";
            EditorChipAll.IsChecked = filter == "";
            EditorChipPending.IsChecked = filter == "pending";
            EditorChipReview.IsChecked = filter is "review" or "translated";
            EditorChipIssues.IsChecked = filter is "issues" or "conflict";
            EditorChipApproved.IsChecked = filter == "approved";
            if (EditorChipGlossary != null)
                EditorChipGlossary.IsChecked = filter == "glossary";
            if (EditorChipLength != null)
                EditorChipLength.IsChecked = filter == "length";
            if (EditorChipBotNotes != null)
                EditorChipBotNotes.IsChecked = filter == "bot-notes";
            UpdateEditorAttention();
            UpdateLengthAuditBanner(filter);
            UpdateBotNotesAuditBanner(filter);
        }
        finally { syncingEditorChips = false; }
        UpdateEditorClearFiltersVisibility();
    }

    private async void RefreshEditorWhileRunningClick(object sender, RoutedEventArgs e) => await RefreshRows();

    private void SelectEditorRow(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        PopulateEditorInspector(Rows.SelectedItem as Unit);
    }

    private void PopulateEditorInspector(Unit? row)
    {
        inspectorDebounceTimer?.Stop();
        if (InspectorSourceText == null) return;
        ShowReviewReason(row);
        DeskRowPosition.Text = row == null ? "" : EditorViewLogic.FormatRowPosition(offset, Rows.SelectedIndex, lastEditorTotalCount);
        updatingInspector = true;
        try
        {
            if (row == null)
            {
                InspectorMetaText.Text = StudioStrings.L("اختر سطراً من الجدول لعرض سياقه وتحريره.", "Choose a row to edit it in context.");
                InspectorSourceText.Text = "";
                InspectorTargetBox.Text = "";
                InspectorTargetBox.IsEnabled = false;
                InspectorLengthText.Text = "";
                InspectorTokensContainer.Visibility = Visibility.Collapsed;
                if (InspectorGlossaryAlertBorder != null) InspectorGlossaryAlertBorder.Visibility = Visibility.Collapsed;
                if (InspectorLengthGuardPanel != null) InspectorLengthGuardPanel.Visibility = Visibility.Collapsed;
                InspectorWarningText.Visibility = Visibility.Collapsed;
                InspectorNeighborsList.ItemsSource = null;
                return;
            }

            InspectorTargetBox.IsEnabled = work == null;
            InspectorMetaText.Text = EditorViewLogic.FormatInspectorMeta(row, scannedEngine, ReadSelectedContentCategories(), English);
            InspectorSourceText.Text = row.Source;
            InspectorTargetBox.Text = row.Target;
            UpdateInspectorTokenAndLengthState(row, row.Source, row.Target, row.Warning, includeGlossary: true);

            var pageUnits = Rows.Items.OfType<Unit>().ToList();
            InspectorNeighborsList.ItemsSource = EditorViewLogic.BuildNeighborSlice(pageUnits, row, English)
                .Select(n => new NeighborRowItem(n.Source, n.TargetPreview, n.IsCurrent,
                    n.UseRtlDirection ? FlowDirection.RightToLeft : FlowDirection.LeftToRight))
                .ToList();
        }
        finally
        {
            updatingInspector = false;
            RefreshEditorLivePreview();
        }
    }

    private void UpdateInspectorGlossaryAlert(string source, string target)
    {
        if (InspectorGlossaryAlertBorder == null) return;
        var glossaryViolations = GlossaryConsistencyChecker.CheckUnit(source, target, cachedManualGlossary, scannedEngine);
        string alert = EditorViewLogic.FormatGlossaryAlert(glossaryViolations, StudioStrings.English);
        if (alert.Length == 0)
        {
            InspectorGlossaryAlertBorder.Visibility = Visibility.Collapsed;
        }
        else
        {
            InspectorGlossaryAlertText.Text = alert;
            InspectorGlossaryAlertBorder.Visibility = Visibility.Visible;
        }
    }

    private void RestartInspectorDebounce()
    {
        if (inspectorDebounceTimer == null)
        {
            inspectorDebounceTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(120)
            };
            inspectorDebounceTimer.Tick += OnInspectorDebounceTick;
        }
        inspectorDebounceTimer.Stop();
        inspectorDebounceTimer.Start();
    }

    private void OnInspectorDebounceTick(object? sender, EventArgs e)
    {
        inspectorDebounceTimer?.Stop();
        if (!IsLoaded) return;
        if (Rows?.SelectedItem is Unit row)
            UpdateInspectorGlossaryAlert(row.Source, row.Target);
        RefreshEditorLivePreview();
    }

    private void FlushInspectorDebounce(bool runUpdates = true)
    {
        inspectorDebounceTimer?.Stop();
        if (!runUpdates || !IsLoaded) return;
        if (Rows?.SelectedItem is Unit row)
            UpdateInspectorGlossaryAlert(row.Source, row.Target);
        else if (InspectorGlossaryAlertBorder != null)
            InspectorGlossaryAlertBorder.Visibility = Visibility.Collapsed;
        RefreshEditorLivePreview();
    }

    private void UpdateInspectorTokenAndLengthState(Unit? row, string source, string target, string savedWarning, bool includeGlossary = true)
    {
        var lengthGuard = EditorViewLogic.BuildLengthGuardPresentation(row, source, target, scannedEngine, English);
        InspectorLengthText.Text = lengthGuard.LengthText;

        if (InspectorLengthGuardPanel != null)
        {
            if (!lengthGuard.ShowPanel)
            {
                InspectorLengthGuardPanel.Visibility = Visibility.Collapsed;
            }
            else
            {
                InspectorLengthGuardPanel.Visibility = Visibility.Visible;
                InspectorLengthBar.Value = lengthGuard.FillPercent;
                InspectorLengthGuardStatusText.Text = lengthGuard.StatusText;
                InspectorLengthGuardBudgetText.Text = lengthGuard.BudgetText;
                InspectorLengthGuardPanel.SetResourceReference(Border.BackgroundProperty, lengthGuard.BackgroundKey);
                InspectorLengthGuardPanel.SetResourceReference(Border.BorderBrushProperty, lengthGuard.BorderKey);
                InspectorLengthGuardStatusText.SetResourceReference(TextBlock.ForegroundProperty, lengthGuard.ForegroundKey);
                InspectorLengthBar.SetResourceReference(ProgressBar.ForegroundProperty, lengthGuard.ForegroundKey);
            }
        }

        if (includeGlossary)
            UpdateInspectorGlossaryAlert(source, target);

        string liveValidation = Tokens.Validate(source, target, scannedEngine);
        var inspections = Tokens.Inspect(source, target, scannedEngine);
        if (inspections.Count == 0)
        {
            InspectorTokensContainer.Visibility = Visibility.Collapsed;
            InspectorTokensList.ItemsSource = null;
        }
        else
        {
            InspectorTokensContainer.Visibility = Visibility.Visible;
            InspectorTokensList.ItemsSource = EditorViewLogic.BuildTokenChips(inspections);

            bool allOk = liveValidation.Length == 0;
            InspectorTokenStatusText.Text = allOk ? StudioStrings.L("✓ الرموز سليمة", "✓ Placeholders valid") : StudioStrings.Diagnostic(liveValidation);
            InspectorTokenStatusText.SetResourceReference(TextBlock.ForegroundProperty, allOk ? "SuccessFg" : "WarningFg");
        }

        string effectiveWarning = liveValidation;
        if (effectiveWarning.Length == 0 && !string.IsNullOrWhiteSpace(savedWarning))
            effectiveWarning = savedWarning;

        InspectorWarningText.Text = StudioStrings.Diagnostic(effectiveWarning);
        InspectorWarningText.Visibility = effectiveWarning.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void InspectorTargetChanged(object sender, TextChangedEventArgs e)
    {
        if (updatingInspector || Rows.SelectedItem is not Unit row) return;
        row.Target = InspectorTargetBox.Text;
        UpdateInspectorTokenAndLengthState(row, row.Source, row.Target, row.Warning, includeGlossary: false);
        RestartInspectorDebounce();
    }

    private void InspectorTargetLostFocus(object sender, RoutedEventArgs e)
    {
        bool hadPending = inspectorDebounceTimer?.IsEnabled == true;
        inspectorDebounceTimer?.Stop();
        if (work == null && Rows.SelectedItem is Unit row && savedTargets.GetValueOrDefault(row.Id) != row.Target)
        {
            if (SaveEdits(commit: false))
            {
                Notify(StudioStrings.L("حُفظ التعديل تلقائياً.", "Edit saved automatically."), NoticeKind.Success);
                PopulateEditorInspector(row);
                UpdateOverview();
                return;
            }
        }
        if (hadPending && IsLoaded)
        {
            if (Rows?.SelectedItem is Unit current)
                UpdateInspectorGlossaryAlert(current.Source, current.Target);
            RefreshEditorLivePreview();
        }
    }

    private void InsertTokenChipClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string token }) InsertProtectedToken(token);
    }

    private void InsertProtectedToken(string token)
    {
        if (work != null || Rows.SelectedItem is not Unit) return;
        int start = InspectorTargetBox.SelectionStart;
        InspectorTargetBox.SelectedText = token;
        InspectorTargetBox.Select(start + token.Length, 0);
        InspectorTargetBox.Focus();
    }

    private void ApproveAndAdvanceClick(object sender, RoutedEventArgs e) => ApproveSelectedAndAdvance();

    private void InspectorTargetKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            ApproveSelectedAndAdvance();
        }
    }

    private async void ApproveSelectedAndAdvance()
    {
        if (work != null || !Rows.IsEnabled || projectPath == null || Rows.SelectedItem is not Unit current) return;
        var selectedSet = Rows.SelectedItems.OfType<Unit>().ToHashSet();
        if (selectedSet.Count == 0) selectedSet.Add(current);
        if (selectedSet.Count > 1 && MessageBox.Show(this,
            L($"اعتماد {selectedSet.Count:N0} سطرًا محددًا؟", $"Approve {selectedSet.Count:N0} selected lines?"),
            "Locara", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (!SaveEdits(approveUnits: selectedSet)) return;

        Notify(L($"اعتُمد النص ({selectedSet.Count}).", $"Approved {selectedSet.Count} line(s)."));
        UpdateOverview();

        var items = Rows.Items.OfType<Unit>().ToList();
        int idx = items.IndexOf(current);
        if (ReviewStatus == "attention")
        {
            // Approved rows may still have real exceptions. Move by position in the refreshed queue.
            var path = projectPath;
            int request = editorRequest + 1;
            await RefreshRows();
            if (path != projectPath || editorRequest != request || !EditorPage.IsSelected || ReviewStatus != "attention") return;
            if (Rows.Items.Count == 0)
            {
                if (offset >= 100) { offset -= 100; await RefreshRows(); }
                return;
            }
            int next = idx + (attentionReasons.ContainsKey(current.Id) ? 1 : 0);
            Rows.SelectedIndex = Math.Clamp(next, 0, Rows.Items.Count - 1);
            if (next >= Rows.Items.Count && EditorNextBtn.IsEnabled) { StepInspectorRow(1); return; }
            Rows.ScrollIntoView(Rows.SelectedItem);
            InspectorTargetBox.Focus();
            return;
        }
        for (int i = idx + 1; i < items.Count; i++)
        {
            if (items[i].Status != "approved")
            {
                Rows.SelectedItem = items[i];
                Rows.ScrollIntoView(items[i]);
                return;
            }
        }
        PopulateEditorInspector(current);
    }

    private async void QuickPinGlossaryClick(object sender, RoutedEventArgs e)
    {
        if (work != null || projectPath is not { } path) return;
        string src = (QuickTermSource.Text ?? "").Trim();
        string tgt = (QuickTermTarget.Text ?? "").Trim();
        if (src.Length == 0 || tgt.Length == 0)
        {
            Notify(StudioStrings.L("أدخل المصطلح الأصلي وترجمته العربية أولاً.", "Enter the source term and its Arabic translation."), NoticeKind.Warning);
            return;
        }
        try
        {
            await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
                store.Glossary(src, tgt);
            });
            QuickTermSource.Clear();
            QuickTermTarget.Clear();
            Notify((StudioStrings.English ? $"Pinned {src} → {tgt} in the glossary." : $"ثُبّت المصطلح «{src} ← {tgt}» في المعجم."));
            await ReloadLoreAndGlossariesAsync();
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); }
    }
}
