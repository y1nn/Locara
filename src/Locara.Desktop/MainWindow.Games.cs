using System.IO;
using System.Windows;
using Locara.Core;
using Microsoft.Win32;

namespace Locara.Desktop;

public partial class MainWindow
{
    private static bool MatchesSource(ProjectStore project, string source) =>
        StringComparer.OrdinalIgnoreCase.Equals(project.Info.Source, source)
        || StringComparer.OrdinalIgnoreCase.Equals(new ProjectSettings(project).GetRenpyOriginFor(project.Info.Source), source);

    private async void StartSteamSource(object sender, RoutedEventArgs e)
    {
        if (work != null) return;
        IReadOnlyList<SteamGame>? games = null;
        await Run(async cancellation =>
            games = await Task.Run(() => SteamLibrary.Discover(cancellation), cancellation));
        if (games == null) return;
        if (games.Count == 0) { Notify(StudioStrings.L("لم يعثر Locara على ألعاب مثبّتة في مكتبات Steam.", "No installed games found in Steam libraries."), NoticeKind.Warning); return; }
        var picker = new SourcePickerWindow(StudioStrings.L("مكتبة Steam", "Steam library"), games, nameof(SteamGame.Display)) { Owner = this };
        if (picker.ShowDialog() == true && picker.Selected is SteamGame game)
            await StartSource(game.Directory);
    }

    private void SourceDragOver(object sender, DragEventArgs e)
    {
        bool canDrop = work == null && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 }
            && e.AllowedEffects.HasFlag(DragDropEffects.Copy);
        e.Effects = canDrop ? DragDropEffects.Copy : DragDropEffects.None;
        if (DropZoneBorder != null && canDrop)
        {
            DropZoneBorder.BorderBrush = ResBrush("AccentIndicator");
            DropZoneBorder.Background = ResBrush("AccentSoft");
        }
        e.Handled = true;
    }

    private void SourceDragLeave(object sender, DragEventArgs e)
    {
        ResetDropZoneVisual();
    }

    private void ResetDropZoneVisual()
    {
        if (DropZoneBorder == null) return;
        DropZoneBorder.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "BorderSubtle");
        DropZoneBorder.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "BgSurface");
    }

    private async void DropSource(object sender, DragEventArgs e)
    {
        e.Handled = true;
        ResetDropZoneVisual();
        if (work == null && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } files)
            await StartSource(files[0]);
    }

    private async void ChooseLanguage(object sender, RoutedEventArgs e)
    {
        if (await SelectLanguage(showWhenUnavailable: true)) await ScanCurrent(openEditor: true);
    }

    private async Task<bool> SelectLanguage(bool showWhenUnavailable)
    {
        if (!showWhenUnavailable && projectPath != null && File.Exists(SourcePath.Text)) return true;
        if (projectPath == null || !Directory.Exists(SourcePath.Text))
        {
            if (showWhenUnavailable) Notify(StudioStrings.L("اختر مجلد اللعبة لعرض كتالوجات اللغة.", "Choose the game folder to see language catalogs."), NoticeKind.Warning);
            return false;
        }
        string path = projectPath;
        bool selected = false;
        await Run(async cancellation =>
        {
            var (languages, current) = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                var service = new ProjectService(project);
                return (service.Languages(cancellation), service.SelectedPackage);
            }, cancellation);
            if (languages.Count < 2 && !showWhenUnavailable) { selected = true; return; }
            if (languages.Count == 0) { Notify(L("لا توجد لغات مصدر.", "No source languages available."), NoticeKind.Warning); return; }
            var initial = languages.FirstOrDefault(language => language.Package == current)
                ?? languages.FirstOrDefault(language => language.Code == "en");
            var picker = new SourcePickerWindow(StudioStrings.L("لغة المصدر", "Source language"), languages, nameof(LanguageSource.Display), initial) { Owner = this };
            if (picker.ShowDialog() != true || picker.Selected is not LanguageSource source) throw new DialogDeclinedException();
            using var project = new ProjectStore(path);
            new ProjectService(project).SelectPackage(source.Package);
            selected = true;
        });
        return selected;
    }

    private async void ShowCapabilities(object sender, RoutedEventArgs e)
    {
        if (projectPath == null) return;
        string path = projectPath, password = ZipPassword.Password;
        if (!TrySyncSourceAdvancedSettings(path, includeEngine: true)) return;
        await Run(async cancellation =>
        {
            var capability = await Task.Run(() =>
            {
                using var project = new ProjectStore(path);
                return new ProjectService(project).Capabilities(password, cancellation);
            }, cancellation);
            SetScanDetails(() => DescribeCapability(capability));
        });
    }

    private static string DescribeCapability(SourceCapability capability)
    {
        string engine = capability.Engine == "generic" ? StudioStrings.L("ملفات عامة", "General files") : capability.Engine;
        if (capability.Version.Length > 0) engine += " " + capability.Version;
        return (StudioStrings.English ? $"{engine}\nReading · {(capability.CanRead ? StudioStrings.L("متاحة", "Available") : StudioStrings.L("تحتاج مصدراً قابلاً للقراءة", "Needs a readable source"))}" : $"{engine}\nالقراءة — {(capability.CanRead ? StudioStrings.L("متاحة", "Available") : StudioStrings.L("تحتاج مصدراً قابلاً للقراءة", "Needs a readable source"))}")
            + (StudioStrings.English ? $"\nRebuild · {(capability.CanBuild ? StudioStrings.L("متاحة للنصوص الممسوحة", "Available for scanned lines") : StudioStrings.L("تحتاج فحصاً بنصوص قابلة للتصدير", "Scan exportable lines first"))}" : $"\nإعادة البناء — {(capability.CanBuild ? StudioStrings.L("متاحة للنصوص الممسوحة", "Available for scanned lines") : StudioStrings.L("تحتاج فحصاً بنصوص قابلة للتصدير", "Scan exportable lines first"))}")
            + (StudioStrings.English ? $"\nTrial from Locara · {(capability.Launch != GameLaunch.None ? StudioStrings.L("متاحة", "Available") : StudioStrings.L("راجع طريقة الإرجاع أدناه", "See restore instructions below"))}\n{StudioStrings.Diagnostic(capability.Deployment)}" : $"\nالتجربة من Locara — {(capability.Launch != GameLaunch.None ? StudioStrings.L("متاحة", "Available") : StudioStrings.L("راجع طريقة الإرجاع أدناه", "See restore instructions below"))}\n{StudioStrings.Diagnostic(capability.Deployment)}")
            + (capability.Arabic.Length == 0 ? "" : "\n" + StudioStrings.Diagnostic(capability.Arabic));
    }

    private async void GenerateRenpy(object sender, RoutedEventArgs e) => await GenerateRenpyCore();

    private async Task GenerateRenpyCore()
    {
        if (projectPath == null || work != null) return;
        string path = projectPath, password = ZipPassword.Password;
        bool switched = false;
        await Run(async cancellation =>
        {
            var (source, capability) = await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
                return (store.Info.Source, new ProjectService(store).Capabilities(password, cancellation));
            }, cancellation);
            if (!capability.CanGenerateTemplates) throw new InvalidOperationException(StudioStrings.Diagnostic(capability.Deployment));
            string sdk = ChooseRenpySdk(path);
            string copy = Path.Combine(Path.GetDirectoryName(path)!, "RenpySources", Guid.NewGuid().ToString("N"));
            await Task.Run(() => GameRuntime.GenerateRenpyTemplates(source, copy, sdk, cancellation), cancellation);
            using var project = new ProjectStore(path);
            if (!StringComparer.OrdinalIgnoreCase.Equals(project.Info.Source, source))
                throw new InvalidOperationException(StudioStrings.L("تغيّر مصدر المشروع أثناء التوليد. افتح النسخة المولّدة من ", "Source changed during generation. Open the generated copy from ") + copy);
            project.ChangeSource(copy, relocated: true, workflowOrigin: source);
            switched = true;
        });
        if (!switched) return;
        if (!await SetProject(path)) return;
        await ScanCurrent(openEditor: true);
    }

    private static string ReadRuntimeSetting(string file)
    {
        string path = Path.Combine(UserData, file);
        return File.Exists(path) ? File.ReadAllText(path).Trim() : "";
    }

    private string ChooseRenpySdk(string path)
    {
        const string setting = "renpy-sdk.txt";
        using var project = new ProjectStore(path);
        var projSettings = new ProjectSettings(project);
        string saved = projSettings.RenpySdk;
        if (Directory.Exists(saved))
        {
            try { GameRuntime.RequireRenpySdk(saved); return saved; }
            catch (FileNotFoundException) { }
        }
        var picker = new OpenFolderDialog { Title = StudioStrings.L("اختر مجلد Ren’Py SDK المطابق للعبة", "Choose the matching Ren’Py SDK folder") };
        string lastUsed = ReadRuntimeSetting(setting);
        if (Directory.Exists(lastUsed)) picker.InitialDirectory = lastUsed;
        if (picker.ShowDialog(this) != true) throw new DialogDeclinedException();
        GameRuntime.RequireRenpySdk(picker.FolderName);
        projSettings.RenpySdk = picker.FolderName;
        File.WriteAllText(Path.Combine(UserData, setting), picker.FolderName);
        return picker.FolderName;
    }

    private async Task<string> ChooseGodot(string version, CancellationToken cancellation)
    {
        const string setting = "godot-runtime.txt";
        string saved = ReadRuntimeSetting(setting);
        if (File.Exists(saved))
        {
            try { await GameRuntime.RequireGodot(saved, version, cancellation); return saved; }
            catch (InvalidOperationException) { }
            catch (IOException) { }
        }
        var picker = new OpenFileDialog { Title = (StudioStrings.English ? $"Select the matching Godot executable ({version})" : $"اختر برنامج Godot المطابق للحزمة ({version})"), Filter = "Godot (*.exe)|*.exe" };
        if (picker.ShowDialog(this) != true) throw new DialogDeclinedException();
        await GameRuntime.RequireGodot(picker.FileName, version, cancellation);
        File.WriteAllText(Path.Combine(UserData, setting), picker.FileName);
        return picker.FileName;
    }

    private async void TryGame(object sender, RoutedEventArgs e) => await TryGameCore();

    private async Task TryGameCore()
    {
        if (work != null) { Notify(StudioStrings.L("انتظر اكتمال العملية أو أوقفها.", "Wait for the operation to finish or stop it."), NoticeKind.Warning); return; }
        if (projectPath == null) { Notify(StudioStrings.L("اختر لعبة أولاً.", "Choose a game first."), NoticeKind.Warning); return; }
        if (!TrySyncSourceAdvancedSettings(projectPath)) return;
        if (!await EnsureOriginalsBeforeActionAsync(StudioStrings.L("تجربة اللعبة المؤقتة", "temporary game trial"))) return;
        string path = projectPath, password = ZipPassword.Password;
        await Run(async cancellation =>
        {
            var (plan, capability, steamTarget, genericSteamGame) = await Task.Run(() =>
            {
                using var store = new ProjectStore(path);
                var service = new ProjectService(store);
                var support = service.Capabilities(password, cancellation);
                if (support.Launch == GameLaunch.None) throw new InvalidOperationException(support.Deployment);
                var preview = service.Preview(password: password, cancellation: cancellation);
                if (support.Launch == GameLaunch.Steam)
                {
                    if (support.Engine == "Star Trucker")
                        return (preview, support, (string?)StarTruckerTrial.ConfirmDestination(store, preview), (SteamGame?)null);
                    var game = SteamGameTrial.ConfirmDestination(store, preview);
                    return (preview, support, (string?)game.Directory, (SteamGame?)game);
                }
                return (preview, support, (string?)null, (SteamGame?)null);
            }, cancellation);

            string output = Path.Combine(path, "outputs", "trial-" + Guid.NewGuid().ToString("N"));
            string copy = output + "-game";
            string target = steamTarget ?? (capability.Launch == GameLaunch.RenpyCopy ? copy : output);
            var review = new BuildReviewWindow(plan, automaticOutput: true, trialDestination: target, launch: capability.Launch) { Owner = this };
            if (review.ShowDialog() != true) throw new DialogDeclinedException();

            string? runtime = capability.Launch switch
            {
                GameLaunch.GodotPack => await ChooseGodot(capability.Version, cancellation),
                GameLaunch.RenpyCopy => ChooseRenpySdk(path),
                _ => null
            };
            SelectStage(PackagesPage);
            var progress = new Progress<string>(message => SetBuildDetails(() => StudioStrings.Diagnostic(message)));
            if (capability.Launch == GameLaunch.Steam)
            {
                if (genericSteamGame != null)
                {
                    var result = await Task.Run(() => SteamGameTrial.RunAsync(path, genericSteamGame, output, plan,
                        password, progress, cancellation), cancellation);
                    packagePath = result.Directory;
                    SetBuildDetails(() => (StudioStrings.English ? $"Restored original {genericSteamGame.Name} files.\nPackage · {result.Directory}" : $"استُعيدت ملفات {genericSteamGame.Name} الأصلية.\nالحزمة — {result.Directory}"));
                    return;
                }
                var stResult = await Task.Run(() => StarTruckerTrial.RunAsync(path, target, output, plan,
                    password, progress, cancellation), cancellation);
                packagePath = stResult.Directory;
                SetBuildDetails(() => (StudioStrings.English ? $"Restored original Star Trucker files.\nPackage · {stResult.Directory}" : $"استُعيدت ملفات Star Trucker الأصلية.\nالحزمة — {stResult.Directory}"));
                return;
            }
            SetBuildDetails(() => StudioStrings.L("يجري بناء نسخة التجربة.", "Building the trial copy."));
            string launched = await Task.Run(async () =>
            {
                using var store = new ProjectStore(path);
                new ProjectService(store).Build(output, password: password, cancellation: cancellation, reviewed: plan);
                store.LastOutput = output;
                if (capability.Launch == GameLaunch.GodotPack)
                    return GameRuntime.LaunchGodot(runtime!, output, cancellation);
                await GameRuntime.LaunchRenpy(store, output, copy, runtime!, cancellation);
                return copy;
            }, cancellation);
            packagePath = output;
            SetBuildDetails(() => (StudioStrings.English ? $"Trial built and launched.\n{launched}\nPackage · {output}" : $"بُنيت نسخة التجربة وبدأ تشغيلها.\n{launched}\nالحزمة — {output}"));
        });
    }
}
