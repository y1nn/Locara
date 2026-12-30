using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private sealed record LiveSampleItem(string Section, string Source, string Target);

    private sealed class BotTermRow(string source, string target, string note, bool canMutate) : System.ComponentModel.INotifyPropertyChanged
    {
        private string target = target;
        private bool canMutate = canMutate;
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

        public string Source { get; } = source;
        public string Target
        {
            get => target;
            set
            {
                string next = value ?? "";
                if (target == next) return;
                target = next;
                PropertyChanged?.Invoke(this, new(nameof(Target)));
            }
        }
        public string Note { get; } = note;
        public string OriginLabel => Note == "lore-bot" ? StudioStrings.L("[بوت الكشّاف]", "[Scout]") : StudioStrings.L("[بوت المشهد]", "[Scene bot]");

        public bool CanMutate
        {
            get => canMutate;
            set
            {
                if (canMutate == value) return;
                canMutate = value;
                PropertyChanged?.Invoke(this, new(nameof(CanMutate)));
            }
        }
    }

    private readonly ObservableCollection<LiveSampleItem> liveSamples = [];
    private readonly ObservableCollection<BotTermRow> botTermRows = [];
    private Dictionary<string, string> cachedManualGlossary = new(StringComparer.OrdinalIgnoreCase);
    private bool loadingLoreSettings;

    private async Task ReloadLoreAndGlossariesAsync()
    {
        if (projectPath is not { } path) return;
        try
        {
            var data = await Task.Run(() =>
            {
                using var store = ProjectStore.OpenReadOnly(path);
                var projSettings = new ProjectSettings(store);
                var team = new TranslationTeam(store);
                string brief = team.Latest is { } plan ? team.WorldBrief(plan) : projSettings.WorldBrief;
                PlayerAddressMode playerAddress = projSettings.PlayerAddress;
                var botEntries = store.BotGlossaryEntries();
                var manual = store.Glossary().OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).ToList();
                return (Brief: brief, PlayerAddress: playerAddress, BotEntries: botEntries, Manual: manual);
            });
            if (!IsLoaded || projectPath != path) return;

            ApplyLoreAndGlossaryData(data.Brief, data.BotEntries, data.Manual, data.PlayerAddress);
        }
        catch (Exception error)
        {
            if (IsLoaded && projectPath == path) Notify(StudioStrings.Error(error), NoticeKind.Error);
        }
    }

    private void ApplyLoreAndGlossaryData(string brief, IReadOnlyList<BotGlossaryEntry> botEntries,
        List<KeyValuePair<string, string>> manual, PlayerAddressMode? playerAddress = null)
    {
        string cleanBrief = brief ?? "";
        WorldBriefText.Text = cleanBrief;
        if (WorldBriefEmptyHint != null)
            WorldBriefEmptyHint.Visibility = string.IsNullOrWhiteSpace(cleanBrief) ? Visibility.Visible : Visibility.Collapsed;

        if (playerAddress is { } mode && PlayerAddressSelector != null)
        {
            loadingLoreSettings = true;
            try
            {
                PlayerAddressSelector.SelectedValue = mode switch
                {
                    PlayerAddressMode.Feminine => "feminine",
                    PlayerAddressMode.Neutral => "neutral",
                    _ => "masculine"
                };
            }
            finally { loadingLoreSettings = false; }
        }

        bool canMutate = work == null;
        WorldBriefText.IsEnabled = canMutate;
        if (SaveWorldBriefBtn != null) SaveWorldBriefBtn.IsEnabled = canMutate;
        if (PlayerAddressSelector != null) PlayerAddressSelector.IsEnabled = canMutate;

        botTermRows.Clear();
        foreach (var entry in botEntries)
            botTermRows.Add(new BotTermRow(entry.Source, entry.Target, entry.Note, canMutate));

        BotTermsEmptyText.Visibility = botTermRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearBotTermsBtn.IsEnabled = botTermRows.Count > 0 && canMutate;
        cachedManualGlossary = manual.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
        Terms.ItemsSource = manual;
        if (Rows?.SelectedItem is Unit selectedRow)
            UpdateInspectorTokenAndLengthState(selectedRow, selectedRow.Source, selectedRow.Target, selectedRow.Warning);

        if (LoreBotBadge != null && work == null)
        {
            bool hasLore = !string.IsNullOrWhiteSpace(cleanBrief) || botTermRows.Count > 0;
            LoreBotBadge.Text = hasLore ? (StudioStrings.English ? $"Ready ({botTermRows.Count:N0} terms)" : $"جاهز ({botTermRows.Count:N0} مصطلح)") : L("في الانتظار", "Waiting");
            LoreBotBadge.SetResourceReference(TextBlock.ForegroundProperty, hasLore ? "SuccessFg" : "TextMuted");
            if (LoreBotDetail != null)
            {
                LoreBotDetail.Text = hasLore
                    ? (string.IsNullOrWhiteSpace(cleanBrief)
                        ? (StudioStrings.English ? $"{botTermRows.Count:N0} terms found · review or pin them" : $"اكتشف البوت {botTermRows.Count:N0} مصطلحاً — انقر للمراجعة أو التثبيت")
                        : cleanBrief)
                    : StudioStrings.L("يبني بطاقة عالم اللعبة ويكتشف الأسماء والمصطلحات تلقائياً", "Build the world brief and discover terms");
            }
        }
    }

    private void WorldBriefTextChanged(object sender, TextChangedEventArgs e)
    {
        if (WorldBriefEmptyHint != null && WorldBriefText != null)
            WorldBriefEmptyHint.Visibility = string.IsNullOrWhiteSpace(WorldBriefText.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PlayerAddressChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || loadingLoreSettings || projectPath is not { } path || work != null) return;
        string tag = PlayerAddressSelector?.SelectedValue as string ?? "masculine";
        PlayerAddressMode mode = tag switch
        {
            "feminine" => PlayerAddressMode.Feminine,
            "neutral" => PlayerAddressMode.Neutral,
            _ => PlayerAddressMode.MasculineDefault
        };
        try
        {
            using var store = new ProjectStore(path);
            new ProjectSettings(store).PlayerAddress = mode;
            Notify(mode switch
            {
                PlayerAddressMode.Feminine => StudioStrings.L("حُفظ أسلوب مخاطبة اللاعب: مؤنث (أنتِ).", "Player address saved · feminine"),
                PlayerAddressMode.Neutral => StudioStrings.L("حُفظ أسلوب مخاطبة اللاعب: محايد / جمع.", "Player address saved · neutral or plural"),
                _ => StudioStrings.L("حُفظ أسلوب مخاطبة اللاعب: مذكر افتراضي (أنتَ).", "Player address saved · masculine (default)")
            });
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); }
    }

    private async void SaveWorldBriefClick(object sender, RoutedEventArgs e)
    {
        if (work != null || projectPath is not { } path) return;
        string brief = (WorldBriefText.Text ?? "").Trim();
        try
        {
            await Task.Run(() =>
            {
                string? latestRunId = null;
                using (var store = new ProjectStore(path))
                {
                    var projSettings = new ProjectSettings(store);
                    projSettings.WorldBrief = brief;
                    var team = new TranslationTeam(store);
                    if (team.Latest is { } latest && latest.Scope == projSettings.SourceScope)
                        latestRunId = latest.Id;
                }
                if (latestRunId != null)
                {
                    var csb = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                    {
                        DataSource = Path.Combine(path, "project.db"),
                        Pooling = false,
                        DefaultTimeout = 5
                    };
                    using var conn = new Microsoft.Data.Sqlite.SqliteConnection(csb.ToString());
                    conn.Open();
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = "PRAGMA busy_timeout=5000; UPDATE team_runs SET world_brief=$brief WHERE id=$id";
                    cmd.Parameters.AddWithValue("$brief", brief);
                    cmd.Parameters.AddWithValue("$id", latestRunId);
                    cmd.ExecuteNonQuery();
                }
            });
            if (!IsLoaded || projectPath != path) return;
            await ReloadLoreAndGlossariesAsync();
            Notify(StudioStrings.L("حُفظت بطاقة عالم اللعبة.", "World brief saved."), NoticeKind.Success);
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); }
    }

    private async void PromoteBotTermClick(object sender, RoutedEventArgs e)
    {
        if (work != null || projectPath is not { } path) return;
        var element = sender as FrameworkElement;
        var row = element?.DataContext as BotTermRow;
        string? termSource = row?.Source ?? element?.Tag as string;
        if (string.IsNullOrWhiteSpace(termSource)) return;
        string? targetOverride = row?.Target?.Trim();
        if (string.IsNullOrEmpty(targetOverride)) targetOverride = null;
        try
        {
            await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
                store.PromoteBotTerm(termSource, targetOverride);
            });
            InvalidateEditorCategoryCache();
            Notify((StudioStrings.English ? $"Pinned {termSource} in the manual glossary." : $"ثُبّت المصطلح «{termSource}» في معجمك اليدوي المعتمد."));
            await ReloadLoreAndGlossariesAsync();
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); }
    }

    private async void RemoveBotTermClick(object sender, RoutedEventArgs e)
    {
        if (work != null || projectPath is not { } path || sender is not Button { Tag: string termSource }) return;
        try
        {
            await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
                store.RemoveBotTerm(termSource);
            });
            Notify((StudioStrings.English ? $"Removed generated term {termSource}." : $"حُذف المصطلح التلقائي «{termSource}»."));
            await ReloadLoreAndGlossariesAsync();
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); }
    }

    private async void ClearBotGlossaryClick(object sender, RoutedEventArgs e)
    {
        if (work != null || projectPath is not { } path || botTermRows.Count == 0) return;
        if (MessageBox.Show(this, StudioStrings.L("سيتم مسح المصطلحات المكتشفة تلقائياً فقط دون المساس بمعجمك اليدوي المعتمد. هل تريد المتابعة؟", "Clear only automatically discovered terms? Manual glossary entries will remain."),
            StudioStrings.L("مسح المصطلحات التلقائية", "Clear generated terms"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        try
        {
            await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
                store.ClearBotGlossary();
            });
            Notify(StudioStrings.L("مُسحت المصطلحات التلقائية.", "Cleared generated terms."));
            await ReloadLoreAndGlossariesAsync();
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); }
    }

    private void AppendLiveSample(string section, string? sampleSource, string? sampleTarget)
    {
        if (string.IsNullOrWhiteSpace(sampleSource) || string.IsNullOrWhiteSpace(sampleTarget)) return;
        string cleanSection = Path.GetFileName(section);
        if (string.IsNullOrWhiteSpace(cleanSection)) cleanSection = section;
        liveSamples.Insert(0, new LiveSampleItem(cleanSection, sampleSource.Trim(), sampleTarget.Trim()));
        while (liveSamples.Count > 24)
            liveSamples.RemoveAt(liveSamples.Count - 1);
        LiveSamplesEmptyText.Visibility = Visibility.Collapsed;
    }
}
