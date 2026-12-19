using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Locara.Core;
using Microsoft.Win32;

namespace Locara.Desktop;

public partial class MainWindow
{
    private static string? PreviousProfile => LocaraPaths.PreviousProjectProfile(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    private void OpenPreviousProjects(object sender, RoutedEventArgs e)
    {
        if (PreviousProfile is not { } profile || work != null || openingProject) return;
        var menu = new ContextMenu { PlacementTarget = PreviousProjects, FlowDirection = FlowDirection };
        string workspace = Path.Combine(profile, "Projects");
        try
        {
            string setting = Path.Combine(profile, "workspace.txt");
            if (File.Exists(setting) && new FileInfo(setting).Length < 32768)
            {
                string saved = File.ReadAllText(setting).Trim();
                if (Path.IsPathFullyQualified(saved)) workspace = saved;
            }
            string recent = Path.Combine(profile, "recent.json");
            if (File.Exists(recent) && new FileInfo(recent).Length < 1024 * 1024)
            {
                var paths = JsonSerializer.Deserialize<List<string?>>(File.ReadAllText(recent)) ?? [];
                foreach (string path in paths.OfType<string>().Where(Path.IsPathFullyQualified)
                    .Distinct(StringComparer.OrdinalIgnoreCase).Take(15))
                {
                    var item = new MenuItem { Header = new TextBlock { Text = path, FlowDirection = FlowDirection.LeftToRight } };
                    item.Click += async (_, _) => await SetProject(path);
                    menu.Items.Add(item);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            Notify(StudioStrings.L("تعذّرت قراءة قائمة النسخة السابقة. اختر مجلد المشروع يدويًا.",
                "Could not read the previous list. Browse to the project folder."), NoticeKind.Warning);
        }
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        var browse = new MenuItem { Header = StudioStrings.L("تصفح مجلد المشاريع السابقة…", "Browse previous projects…") };
        browse.Click += async (_, _) =>
        {
            var dialog = new OpenFolderDialog { Title = StudioStrings.L("اختر مجلد مشروع سابق", "Choose a previous project"),
                InitialDirectory = Directory.Exists(workspace) ? workspace : profile };
            if (dialog.ShowDialog(this) == true) await SetProject(dialog.FolderName);
        };
        menu.Items.Add(browse);
        menu.IsOpen = true;
    }
}
