using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Locara.Core;

namespace Locara.Desktop;

public partial class MainWindow
{
    private static string DisplayProfileName(string name) => SavedProviderProfile.FormatDisplayName(name);

    private ProviderBudget savedBudget = ProviderProfileStore.DefaultBudget;
    private bool loadingProfile;
    private List<SavedProviderProfile> savedProfiles = [];
    private string activeProfileId = "default";

    private SavedProviderProfile ActiveProfile =>
        savedProfiles.FirstOrDefault(p => p.Id == activeProfileId) ?? savedProfiles[0];

    private void LoadProviderSettings()
    {
        try
        {
            var loaded = ProviderProfileStore.Load(UserData);
            savedProfiles = loaded.Profiles;
            activeProfileId = loaded.ActiveProfileId;
            if (loaded.HasLoadedBudget)
            {
                CharacterBudget.Text = loaded.Budget.Characters.ToString();
                RequestBudget.Text = loaded.Budget.Requests.ToString();
                savedBudget = loaded.Budget;
                if (UnlimitedBudget != null) UnlimitedBudget.IsChecked = loaded.Budget.Unlimited;
            }
            else if (UnlimitedBudget != null)
            {
                UnlimitedBudget.IsChecked = true;
            }

            BindProfileSelector();
            ApplyProfileToUi(ActiveProfile);
            RefreshRoutingOptions();
            UpdateBudgetCapBadge();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            savedProfiles = [ProviderProfileStore.DefaultProfile()];
            activeProfileId = "default";
            BindProfileSelector();
            ApplyProfileToUi(ActiveProfile);
            RefreshRoutingOptions();
            Notify(StudioStrings.L("تعذّرت قراءة إعدادات المزوّد. ", "Cannot read provider settings. ") + StudioStrings.Error(error), NoticeKind.Error);
        }
    }

    private void BindProfileSelector()
    {
        loadingProfile = true;
        try
        {
            ProfileSelector.ItemsSource = null;
            ProfileSelector.ItemsSource = savedProfiles.ToList();
            ProfileSelector.SelectedItem = savedProfiles.FirstOrDefault(p => p.Id == activeProfileId) ?? savedProfiles[0];
            DeleteProfileButton.IsEnabled = savedProfiles.Count > 1;
        }
        finally { loadingProfile = false; }
    }

    private void ApplyProfileToUi(SavedProviderProfile profile)
    {
        loadingProfile = true;
        try
        {
            activeProfileId = profile.Id;
            ProfileNameInput.Text = profile.DisplayName;
            foreach (ComboBoxItem item in Provider.Items)
                if (item.Content?.ToString() == profile.Provider) Provider.SelectedItem = item;
            ApiUrl.Text = profile.BaseUrl ?? "";
            string cert = !string.IsNullOrWhiteSpace(profile.CertificateSha256) ? profile.CertificateSha256 : ReadSavedCertificate();
            CertificateSha256.Text = cert;
            CertificateOptions.IsExpanded = cert.Length > 0;
            JsonMode.IsChecked = profile.JsonMode;
            if (RequestTimeoutInput != null)
                RequestTimeoutInput.Text = (profile.TimeoutSeconds > 0 ? profile.TimeoutSeconds : ApiProvider.DefaultTimeoutSeconds).ToString();
            Region.Text = profile.Region;
            ApiKey.Clear();
            Model.ItemsSource = profile.CachedModels is { Length: > 0 } ? profile.CachedModels : null;
            Model.Text = profile.Model;
            if (profile.CachedModels is { Length: > 0 })
            {
                ModelListStatus.SetResourceReference(TextBlock.ForegroundProperty, "AccentIndicator");
                ModelListStatus.Text = (StudioStrings.English ? $"Cached models for this connection · {profile.CachedModels.Length}" : $"النماذج المحفوظة لهذا الاتصال · {profile.CachedModels.Length}");
                ModelListStatus.Visibility = Visibility.Visible;
            }
            else
            {
                ModelListStatus.Visibility = Visibility.Collapsed;
            }
            DeleteProfileButton.IsEnabled = savedProfiles.Count > 1;
            RefreshSavedKeyIndicator();
            UpdateLocalEndpointUiHints();
        }
        finally { loadingProfile = false; }
        RefreshProviderSummary();
    }

    private void UpdateLocalEndpointUiHints()
    {
        if (LocalApiKeyHint == null || Provider?.SelectedItem == null) return;
        bool isLocal = LocalLlmPresets.IsLocalEndpoint(Selected(Provider), ApiUrl?.Text);
        LocalApiKeyHint.Visibility = isLocal ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SelectProviderProfile(object sender, SelectionChangedEventArgs e)
    {
        if (loadingProfile || ProfileSelector.SelectedItem is not SavedProviderProfile selected) return;
        ApplyProfileToUi(selected);
        if (!PersistProfilesFile()) return;
        RefreshRoutingOptions();
        SchedulePreRunCostEstimate();
        Notify((StudioStrings.English ? $"Switched to {selected.DisplayName}." : $"تم التبديل إلى اتصال «{selected.Name}»."));
    }

    private void AddProviderProfile(object sender, RoutedEventArgs e)
    {
        string name = ProviderProfileStore.NextUniqueProfileName(savedProfiles, StudioStrings.English);
        var created = new SavedProviderProfile(Guid.NewGuid().ToString("N"), name, "openai-compatible", "", null, "");
        savedProfiles.Add(created);
        activeProfileId = created.Id;
        BindProfileSelector();
        ApplyProfileToUi(created);
        RefreshRoutingOptions();
        ProfileNameInput.Focus();
        ProfileNameInput.SelectAll();
        Notify(StudioStrings.L("أدخل اسم الاتصال الجديد وبياناته ثم اضغط «حفظ ملف الاتصال».", "Enter the new connection name and details, then save the profile."), NoticeKind.Warning);
    }

    private void DeleteProviderProfile(object sender, RoutedEventArgs e)
    {
        if (savedProfiles.Count <= 1)
        {
            Notify(StudioStrings.L("يجب الإبقاء على ملف اتصال واحد على الأقل.", "Keep at least one connection profile."), NoticeKind.Warning);
            return;
        }
        var current = ActiveProfile;
        if (MessageBox.Show(this, (StudioStrings.English ? $"Delete {current.DisplayName} and its saved key?" : $"هل تريد حذف ملف الاتصال «{current.Name}» ومفتاحه المحفوظ؟"),
            StudioStrings.L("حذف ملف الاتصال", "Delete connection profile"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        try
        {
            if (!ProviderCredentialLifecycle.DeleteProfile(savedProfiles, ref activeProfileId,
                () => PersistProfilesFile(), ProviderCredentials.DeleteTarget, out var deleted) || deleted == null)
            {
                BindProfileSelector();
                RefreshSavedKeyIndicator();
                RefreshProviderSummary();
                return;
            }
            BindProfileSelector();
            ApplyProfileToUi(ActiveProfile);
            RefreshRoutingOptions();
            Notify((StudioStrings.English ? $"Deleted {deleted.DisplayName}." : $"تم حذف ملف الاتصال «{deleted.Name}»."));
        }
        catch (Exception error)
        {
            BindProfileSelector();
            RefreshSavedKeyIndicator();
            RefreshProviderSummary();
            Notify(StudioStrings.Error(error), NoticeKind.Error);
        }
    }

    private bool PersistProfilesFile(bool saveBudget = false)
    {
        try
        {
            if (!ProviderProfileStore.TryUpdateBudget(savedBudget, saveBudget, UnlimitedBudget.IsChecked == true,
                CharacterBudget.Text, RequestBudget.Text, out var budget))
                return false;
            ProviderProfileStore.Save(UserData, activeProfileId, budget, savedProfiles);
            savedBudget = budget;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Notify(StudioStrings.L("تعذّر حفظ ملفات الاتصال. قد تبقى بعض التغييرات في الجلسة الحالية فقط. ", "Cannot save profiles. Some changes may last only for this session. ") + StudioStrings.Error(error), NoticeKind.Error);
            return false;
        }
    }

    private Dictionary<string, ProviderOptions> BuildProviderProfiles(ProviderOptions primary) =>
        ProviderProfileStore.BuildOptionsMap(savedProfiles, activeProfileId, primary, ProviderCredentials.Read);

    private IReadOnlyList<string> GetModelsForProfile(string? profileName) =>
        ProviderProfileStore.GetModelsForProfile(savedProfiles, activeProfileId, Model.Text, profileName);

    private void RefreshSavedKeyIndicator()
    {
        try { KeepApiKey.IsChecked = ActiveProfile.RememberKey != false && ProviderCredentials.Read(ReadConnection(useSavedKey: false), activeProfileId).Length > 0; }
        catch { KeepApiKey.IsChecked = false; }
    }

    private ProviderConnectionInput ReadConnectionInput() => new(
        Selected(Provider),
        Model.Text,
        ApiKey.Password,
        ApiUrl.Text,
        Region.Text,
        CertificateSha256.Text,
        JsonMode.IsChecked == true,
        RequestTimeoutInput?.Text);

    private ProviderOptions ReadConnection(bool useSavedKey = true, bool allowIncomplete = false) =>
        ProviderProfileStore.BuildConnectionOptions(ReadConnectionInput(), ActiveProfile, useSavedKey, allowIncomplete, ProviderCredentials.Read);

    private ProviderOptions ReadProvider(bool team = false) =>
        ProviderProfileStore.BuildProviderOptions(
            ReadConnection(allowIncomplete: team),
            RequestTimeoutInput.Text,
            UnlimitedBudget.IsChecked == true,
            CharacterBudget.Text,
            RequestBudget.Text,
            SelectedBatchSize(),
            team);

    private void ResetModelCatalog()
    {
        string current = Model.Text;
        Model.ItemsSource = null;
        Model.Text = current;
        ModelListStatus.Visibility = Visibility.Collapsed;
    }

    private string ReadSavedCertificate()
    {
        try { return ProviderProfileStore.ReadSavedCertificate(UserData, Selected(Provider), ApiUrl.Text); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Notify(StudioStrings.L("تعذّرت قراءة بصمة شهادة الخادم المحفوظة.", "Cannot read the saved server certificate fingerprint."), NoticeKind.Error);
            return "";
        }
    }

    private static void SaveCertificate(Uri address, string? fingerprint) =>
        ProviderProfileStore.SaveCertificate(UserData, address, fingerprint);

    private async void FetchModels(object sender, RoutedEventArgs e)
    {
        ModelListStatus.Text = "";
        ModelListStatus.Visibility = Visibility.Collapsed;
        IReadOnlyList<string>? choices = null;
        await Run(async cancellation =>
        {
            var options = ReadConnection();
            ProviderReadiness.RequireKey(options);
            IReadOnlyList<string> models;
            try { models = await ApiProvider.ListModels(options, cancellation); }
            catch (PrivateServerCertificateException error)
            {
                CertificateOptions.IsExpanded = true;
                string message = (StudioStrings.English ? $"Server {error.Endpoint.Authority} presented a self-signed certificate.\n\n" : $"قدّم الخادم {error.Endpoint.Authority} شهادة ذاتية التوقيع.\n\n")
                    + (StudioStrings.English ? $"SHA-256 fingerprint read by Locara\n{error.Fingerprint}\n\n" : $"بصمة SHA-256 التي قرأها Locara\n{error.Fingerprint}\n\n")
                    + StudioStrings.L("قارنها ببصمة الشهادة من مسؤول الخادم أو من ملفها على الخادم. هل تطابقت وتريد حفظها لهذا العنوان؟", "Compare this with the fingerprint from the server administrator or certificate file. Does it match, and do you want to save it for this address?");
                if (MessageBox.Show(this, message, StudioStrings.L("مراجعة شهادة الخادم", "Review server certificate"), MessageBoxButton.YesNo,
                    MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                    throw new DialogDeclinedException();
                cancellation.ThrowIfCancellationRequested();
                SaveCertificate(error.Endpoint, error.Fingerprint);
                CertificateSha256.Text = error.Fingerprint;
                models = await ApiProvider.ListModels(options with { CertificateSha256 = error.Fingerprint }, cancellation);
            }
            catch (HttpRequestException error) when (error.HttpRequestError == HttpRequestError.SecureConnectionError
                && options.Provider == "openai-compatible")
            {
                CertificateOptions.IsExpanded = true;
                throw;
            }
            string current = Model.Text;
            Model.ItemsSource = models;
            Model.Text = current;
            if (models.Count > 0)
            {
                int idx = savedProfiles.FindIndex(p => p.Id == activeProfileId);
                if (idx >= 0)
                {
                    savedProfiles[idx] = savedProfiles[idx] with { CachedModels = models.ToArray() };
                    if (!PersistProfilesFile()) return;
                    RefreshRoutingOptions();
                    SchedulePreRunCostEstimate();
                }
            }
            ModelListStatus.Text = models.Count == 0 ? StudioStrings.L("لم يعرض الخادم نماذج. يمكنك كتابة اسم النموذج.", "The server listed no models. Enter a model name manually.")
                : (StudioStrings.English ? $"Available server models · {models.Count}" : $"النماذج المتاحة من الخادم · {models.Count}");
            ModelListStatus.Visibility = Visibility.Visible;
            ModelListStatus.SetResourceReference(TextBlock.ForegroundProperty, models.Count == 0 ? "WarningFg" : "AccentIndicator");
            if (models.Count == 0) Notify(ModelListStatus.Text, NoticeKind.Warning);
            choices = models;
        });
        if (choices?.Count > 0)
        {
            Model.Focus();
            Model.IsDropDownOpen = true;
        }
    }

    private void SaveProvider(object sender, RoutedEventArgs e)
    {
        try
        {
            if (RequestTimeoutInput != null)
            {
                if (!int.TryParse((RequestTimeoutInput.Text ?? "").Trim(), out int parsedTimeout)
                    || parsedTimeout < ApiProvider.MinTimeoutSeconds || parsedTimeout > ApiProvider.MaxTimeoutSeconds)
                    throw new ArgumentException((StudioStrings.English ? $"Enter a request timeout in seconds ({ApiProvider.MinTimeoutSeconds}–{ApiProvider.MaxTimeoutSeconds})." : $"أدخل مهلة طلب صالحة بالثواني ({ApiProvider.MinTimeoutSeconds}–{ApiProvider.MaxTimeoutSeconds})."));
            }

            bool keepKey = KeepApiKey.IsChecked == true;
            var options = ReadConnection(useSavedKey: keepKey);
            ApiProvider.ResolveEndpoint(options);
            string profileName = string.IsNullOrWhiteSpace(ProfileNameInput.Text)
                ? (ActiveProfile.Name.Length > 0 ? ActiveProfile.Name : options.Provider)
                : ProfileNameInput.Text.Trim();
            if (profileName == ActiveProfile.DisplayName) profileName = ActiveProfile.Name;
            if (savedProfiles.Any(p => p.Id != activeProfileId && p.Name.Equals(profileName, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException((StudioStrings.English ? $"A profile named {profileName} already exists. Choose a different name." : $"يوجد ملف اتصال آخر بنفس الاسم «{profileName}». اختر اسماً مختلفاً."));

            string[]? cachedModels = Model.ItemsSource is IEnumerable<string> items
                ? items.Where(m => !string.IsNullOrWhiteSpace(m)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
                : ActiveProfile.CachedModels;
            if (!string.IsNullOrWhiteSpace(options.Model) && (cachedModels == null || !cachedModels.Contains(options.Model, StringComparer.OrdinalIgnoreCase)))
                cachedModels = cachedModels == null ? [options.Model] : [options.Model, .. cachedModels];

            var updated = new SavedProviderProfile(activeProfileId, profileName, options.Provider, options.Model,
                options.BaseUrl, options.Region ?? "", options.CertificateSha256, options.JsonMode, cachedModels, options.TimeoutSeconds);

            bool effectiveKeepKey;
            bool saved;
            try
            {
                saved = ProviderCredentialLifecycle.SaveProfile(
                    savedProfiles,
                    activeProfileId,
                    updated,
                    options,
                    ApiKey.Password,
                    keepKey,
                    () => PersistProfilesFile(),
                    ProviderCredentials.Write,
                    ProviderCredentials.DeleteTarget,
                    out effectiveKeepKey);
            }
            catch
            {
                BindProfileSelector();
                RefreshSavedKeyIndicator();
                RefreshProviderSummary();
                throw;
            }
            if (!saved)
            {
                BindProfileSelector();
                RefreshSavedKeyIndicator();
                RefreshProviderSummary();
                return;
            }

            KeepApiKey.IsChecked = effectiveKeepKey;
            var address = ApiProvider.ResolveBaseAddress(options);
            if (options.Provider == "openai-compatible" && address.Scheme == Uri.UriSchemeHttps)
                SaveCertificate(address, options.CertificateSha256);
            ProviderProfileStore.SaveLegacySettings(UserData, options, savedBudget);

            BindProfileSelector();
            ProfileNameInput.Text = DisplayProfileName(profileName);
            RefreshRoutingOptions();
            RefreshProviderSummary();
            RefreshSavedKeyIndicator();
            UpdateLocalEndpointUiHints();
            SchedulePreRunCostEstimate();
            Notify((StudioStrings.English ? $"Saved connection profile {DisplayProfileName(profileName)}." : $"حُفظ ملف الاتصال «{profileName}»."), NoticeKind.Success);
        }
        catch (Exception error) { Notify(StudioStrings.Error(error), NoticeKind.Error); }
    }

    private async void ApplyOllamaPresetClick(object sender, RoutedEventArgs e) =>
        await ApplyLocalLlmPresetAsync(LocalLlmPresets.Ollama);

    private async void ApplyLmStudioPresetClick(object sender, RoutedEventArgs e) =>
        await ApplyLocalLlmPresetAsync(LocalLlmPresets.LmStudio);

    private async Task ApplyLocalLlmPresetAsync(LocalLlmPreset preset)
    {
        if (work != null)
        {
            Notify(StudioStrings.L("أوقف المهمة الحالية قبل تبديل إعدادات المزوّد.", "Stop the current task before changing providers."), NoticeKind.Warning);
            return;
        }

        SavedProviderProfile target;
        try
        {
            if (!ProviderCredentialLifecycle.ApplyLocalPreset(savedProfiles, ref activeProfileId, preset,
                () => PersistProfilesFile(), ProviderCredentials.DeleteTarget, out var applied) || applied == null)
            {
                BindProfileSelector();
                RefreshSavedKeyIndicator();
                RefreshProviderSummary();
                return;
            }
            target = applied;
        }
        catch (Exception error)
        {
            BindProfileSelector();
            RefreshSavedKeyIndicator();
            RefreshProviderSummary();
            Notify(StudioStrings.Error(error), NoticeKind.Error);
            return;
        }

        BindProfileSelector();
        ApplyProfileToUi(target);
        ApiKey.Clear();

        loadingRouting = true;
        try
        {
            if (WorkersCount != null)
                WorkersCount.SelectedValue = preset.DefaultWorkers.ToString();
            if (BatchSizeChoice != null)
                BatchSizeChoice.SelectedValue = preset.DefaultBatchSize.ToString();
        }
        finally { loadingRouting = false; }
        UpdateBotAdvancedSummary();

        if (projectPath is { } openProjectPath)
        {
            try
            {
                using var store = new ProjectStore(openProjectPath);
                var team = new TranslationTeam(store);
                team.Settings = team.Settings with { Workers = SelectedWorkers(), BatchSize = SelectedBatchSize() };
            }
            catch (Exception error)
            {
                Notify(StudioStrings.L("تعذّر حفظ إعدادات الفريق. ", "Cannot save team settings. ") + StudioStrings.Error(error), NoticeKind.Error);
                return;
            }
        }

        RefreshRoutingOptions();
        RefreshProviderSummary();
        SchedulePreRunCostEstimate();
        Notify((StudioStrings.English ? $"Activated {DisplayProfileName(preset.ProfileName)} · looking for local models at {preset.BaseUrl}…" : $"تم تفعيل {preset.ProfileName} — جارٍ البحث عن النماذج المحلية على {preset.BaseUrl}…"), NoticeKind.Progress);

        try
        {
            var probeOptions = LocalLlmPresets.ToProviderOptions(preset, target.Model);
            using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(recoveryLifetime.Token);
            probeCts.CancelAfter(TimeSpan.FromSeconds(5));
            var models = await ApiProvider.ListModels(probeOptions, probeCts.Token);
            if (!IsLoaded || !SettingsPage.IsSelected || activeProfileId != target.Id || ApiUrl.Text.Trim() != preset.BaseUrl || work != null) return;

            if (models.Count > 0)
            {
                string selectedModel = !string.IsNullOrWhiteSpace(target.Model)
                    && models.Contains(target.Model, StringComparer.OrdinalIgnoreCase)
                    ? target.Model
                    : models[0];
                loadingProfile = true;
                try
                {
                    Model.ItemsSource = models;
                    Model.Text = selectedModel;
                }
                finally { loadingProfile = false; }

                ModelListStatus.SetResourceReference(TextBlock.ForegroundProperty, "AccentIndicator");
                ModelListStatus.Text = (StudioStrings.English ? $"Available models from {preset.Name} · {models.Count}" : $"النماذج المتاحة من {preset.Name} · {models.Count}");
                ModelListStatus.Visibility = Visibility.Visible;

                int idx = savedProfiles.FindIndex(p => p.Id == target.Id);
                if (idx >= 0)
                {
                    savedProfiles[idx] = savedProfiles[idx] with
                    {
                        Model = selectedModel,
                        CachedModels = models.ToArray()
                    };
                    if (!PersistProfilesFile()) return;
                }

                RefreshRoutingOptions();
                RefreshProviderSummary();
                SchedulePreRunCostEstimate();
                Notify((StudioStrings.English ? $"Activated {DisplayProfileName(preset.ProfileName)} · model {selectedModel} · {preset.DefaultWorkers} workers · {preset.DefaultBatchSize} lines/batch · {preset.DefaultTimeoutSeconds}s timeout." : $"تم تفعيل {preset.ProfileName} · النموذج: {selectedModel} · {preset.DefaultWorkers} بوت · {preset.DefaultBatchSize} نصوص/دفعة · مهلة {preset.DefaultTimeoutSeconds}ث."));
            }
            else
            {
                Model.ItemsSource = null;
                ModelListStatus.SetResourceReference(TextBlock.ForegroundProperty, "WarningFg");
                ModelListStatus.Text = (StudioStrings.English ? $"Connected to {preset.Name}, but no models are loaded." : $"متصل بـ {preset.Name} لكن لا توجد نماذج محمّلة حالياً.");
                ModelListStatus.Visibility = Visibility.Visible;
                Notify((StudioStrings.English ? $"Activated {DisplayProfileName(preset.ProfileName)} ({preset.BaseUrl}). Load a model in {preset.Name} and fetch models." : $"تم تفعيل {preset.ProfileName} ({preset.BaseUrl}) — حمّل نموذجاً في {preset.Name} ثم اضغط «جلب النماذج»."));
            }
        }
        catch (OperationCanceledException) when (recoveryLifetime.IsCancellationRequested)
        {
            return;
        }
        catch (Exception)
        {
            if (!IsLoaded || !SettingsPage.IsSelected || activeProfileId != target.Id || ApiUrl.Text.Trim() != preset.BaseUrl || work != null) return;
            ModelListStatus.SetResourceReference(TextBlock.ForegroundProperty, "WarningFg");
            ModelListStatus.Text = (StudioStrings.English ? $"No running {preset.Name} server detected ({preset.BaseUrl})." : $"لم يُكتشف خادم {preset.Name} قيد التشغيل حالياً ({preset.BaseUrl}).");
            ModelListStatus.Visibility = Visibility.Visible;
            Notify((StudioStrings.English ? $"Activated {DisplayProfileName(preset.ProfileName)} ({preset.BaseUrl}). Start {preset.Name} and fetch models." : $"تم تفعيل {preset.ProfileName} ({preset.BaseUrl}) — شغّل {preset.Name} ثم اضغط «جلب النماذج»."));
            SchedulePreRunCostEstimate();
        }
    }

    private void ForgetProviderKey(object sender, RoutedEventArgs e)
    {
        try
        {
            var editedRaw = new ProviderOptions(
                Selected(Provider),
                Model.Text.Trim(),
                "",
                string.IsNullOrWhiteSpace(ApiUrl.Text) ? null : ApiUrl.Text.Trim(),
                Region.Text.Trim(),
                CertificateSha256: CertificateSha256.Text.Trim(),
                JsonMode: JsonMode.IsChecked == true);

            if (!ProviderCredentialLifecycle.ForgetActiveKey(
                savedProfiles,
                activeProfileId,
                editedRaw,
                () => PersistProfilesFile(),
                ProviderCredentials.DeleteTarget))
            {
                RefreshSavedKeyIndicator();
                RefreshProviderSummary();
                return;
            }

            ApiKey.Clear();
            KeepApiKey.IsChecked = false;
            RefreshProviderSummary();
            RefreshSavedKeyIndicator();
            Notify(StudioStrings.L("أُزيل المفتاح المحفوظ لهذا الاتصال.", "Removed the saved key for this connection."), NoticeKind.Success);
        }
        catch (Exception error)
        {
            RefreshSavedKeyIndicator();
            RefreshProviderSummary();
            Notify(StudioStrings.Error(error), NoticeKind.Error);
        }
    }
}
