using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Locara.Core;

namespace Locara.Desktop;

internal sealed class WorldMemoryWindow : Window
{
    internal bool Saved { get; private set; }

    internal WorldMemoryWindow(Window owner, string title, string path, WorldMemory original, Func<bool> isCurrentProject)
    {
        var facts = original.Facts.ToList();
        var panel = new StackPanel();
        DialogUiHelpers.ConfigureToolWindow(this, owner, title, "WorldMemory", panel, 720, 600);
        panel.Children.Add(DialogUiHelpers.CreateToolText(L("أضف ملاحظة للمصدر الحالي. يُبحث عن الاسم أو العبارة كاملة في النص أو سياقه. اربط الأحداث السابقة بعبارة تدل على مشهد لاحق.",
            "Add a note for this source. A whole name or phrase in a line or its context triggers it. For prior events, use a cue from a later scene.")));
        string[] labels = [L("المتحدث", "Speaker"), L("العلاقة", "Relationship"), L("الأسلوب", "Style"),
            L("الموقع", "Location"), L("المصطلح", "Terminology"), L("حدث سابق", "Prior event")];
        var list = new ListBox { Height = 145 };
        AutomationProperties.SetAutomationId(list, "MemoryFacts");
        panel.Children.Add(list);
        var kind = new ComboBox { ItemsSource = labels, SelectedIndex = 0, Width = 165, Margin = new Thickness(0, 0, 8, 0) };
        AutomationProperties.SetName(kind, L("الفئة", "Category"));
        var match = new TextBox { MaxLength = 120 };
        AutomationProperties.SetAutomationId(match, "MemoryMatch");
        var note = new TextBox
        {
            MaxLength = 480, TextWrapping = TextWrapping.Wrap, Height = 66,
            AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        AutomationProperties.SetAutomationId(note, "MemoryNote");
        string matchLabel = L("الفئة والاسم أو العبارة", "Category and matching name or phrase");
        string noteLabel = L("معلومة للمترجم", "Translation reference");
        AutomationProperties.SetName(match, matchLabel);
        AutomationProperties.SetName(note, noteLabel);
        panel.Children.Add(DialogUiHelpers.CreateToolText(matchLabel));
        var row = new DockPanel();
        row.Children.Add(kind);
        row.Children.Add(match);
        panel.Children.Add(row);
        panel.Children.Add(DialogUiHelpers.CreateToolText(noteLabel));
        panel.Children.Add(note);
        var status = DialogUiHelpers.CreateToolText("");
        var share = new CheckBox
        {
            IsChecked = original.IncludeInRequests, Margin = new Thickness(0, 6, 0, 6),
            Content = DialogUiHelpers.CreateToolText(L("أسمح بإرسال الملاحظات المطابقة إلى مزوّدي ترجمة الفريق والمراجعة ومعاينة العيّنة ضمن حدود السياق.",
                "Allow matching notes to be sent to team translation, review and sample providers within the context budget."))
        };
        AutomationProperties.SetAutomationId(share, "MemoryShare");

        void Refresh()
        {
            list.ItemsSource = facts.Select(f => $"{labels[(int)f.Kind]} · {f.Match} — {f.Note}").ToArray();
            list.SelectedIndex = -1;
            match.Clear();
            note.Clear();
            status.Text = L($"الملاحظات {facts.Count} من {WorldMemory.Limit}", $"{facts.Count} of {WorldMemory.Limit} notes");
        }

        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedIndex < 0) return;
            var fact = facts[list.SelectedIndex];
            kind.SelectedIndex = (int)fact.Kind;
            match.Text = fact.Match;
            note.Text = fact.Note;
        };

        var actions = new WrapPanel();
        actions.Children.Add(DialogUiHelpers.CreateToolButton(L("إضافة أو تحديث المحدّد", "Add or update selected"), "MemoryApply", (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(match.Text) || string.IsNullOrWhiteSpace(note.Text) || kind.SelectedIndex < 0)
            { status.Text = L("أدخل العبارة والملاحظة.", "Enter both a phrase and a note."); return; }
            var fact = new WorldFact((WorldFactKind)kind.SelectedIndex, match.Text.Trim(), note.Text.Trim());
            if (list.SelectedIndex >= 0) facts[list.SelectedIndex] = fact;
            else if (facts.Count < WorldMemory.Limit) facts.Add(fact);
            else { status.Text = L("بلغت الحد الأقصى.", "Note limit reached."); return; }
            Refresh();
        }));
        actions.Children.Add(DialogUiHelpers.CreateToolButton(L("جديد", "New"), "MemoryNew", (_, _) => Refresh()));
        actions.Children.Add(DialogUiHelpers.CreateToolButton(L("حذف المحدّد", "Remove selected"), "MemoryRemove", (_, _) =>
        {
            if (list.SelectedIndex >= 0) { facts.RemoveAt(list.SelectedIndex); Refresh(); }
        }));
        panel.Children.Add(actions);
        panel.Children.Add(share);
        panel.Children.Add(status);
        panel.Children.Add(DialogUiHelpers.CreateToolButton(L("حفظ القائمة", "Save list"), "MemorySave", (_, _) =>
        {
            var selected = list.SelectedIndex >= 0 ? facts[list.SelectedIndex] : null;
            if ((selected?.Match ?? "") != match.Text || (selected?.Note ?? "") != note.Text ||
                (selected != null && kind.SelectedIndex != (int)selected.Kind))
            { status.Text = L("أضف الملاحظة أو حدّثها أولاً.", "Add or update the note first."); return; }
            try
            {
                using var project = new ProjectStore(path);
                var edited = original with { Facts = facts.ToArray(), IncludeInRequests = share.IsChecked == true };
                if (!isCurrentProject() || !edited.TrySave(project, original))
                { status.Text = L("تغيّر المشروع. افتح القائمة مجددًا.", "The project changed. Reopen the list."); return; }
                Saved = true;
                Close();
            }
            catch (Exception ex) { status.Text = StudioStrings.Error(ex); }
        }));
        Refresh();
    }

    private static string L(string ar, string en) => StudioStrings.L(ar, en);
}
