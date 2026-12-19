using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Locara.Core;

namespace Locara.Desktop;

internal sealed class DiagnosticLanguageWindow : Window
{
    internal string SelectedLocale { get; private set; } = "";

    internal DiagnosticLanguageWindow(TargetLanguageSlotResolution resolution)
    {
        Title = StudioStrings.L("لغة التشخيص", "Diagnostic language");
        Width = 560;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FlowDirection = StudioStrings.English ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
        UseLayoutRounding = true;
        ThemeManager.AttachWindow(this);

        var layout = DialogLayout.Create(Title, StudioStrings.L(
            "اختر اللغة التي ستفعّلها في اللعبة لرؤية العينات. يُطبّق اختيارك على حزمة التشخيص هذه فقط.",
            "Choose the language you will select in the game to see the samples. Your choice applies to this diagnostic build only."));
        var footer = DialogLayout.AddFooter(layout);
        var build = new Button { Content = StudioStrings.L("بناء حزمة التشخيص", "Build diagnostic package"), IsDefault = true };
        build.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        footer.Children.Add(build);
        footer.Children.Add(DialogLayout.CancelButton());

        var content = new StackPanel();
        if (resolution.SavedSlotUnavailable || resolution.AvailableSlots.Count == 1)
        {
            content.Children.Add(new TextBlock
            {
                Text = resolution.SavedSlotUnavailable
                    ? StudioStrings.L($"اللغة المحفوظة ({resolution.SavedSlot}) غير متاحة. اختر لغة متاحة للمتابعة.",
                        $"The saved language ({resolution.SavedSlot}) is unavailable. Select an available language to continue.")
                    : StudioStrings.L("تتوفر اللغة الأصلية فقط لهذا المصدر.", "Only the original language is available for this source."),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            });
        }
        var picker = new ComboBox { SelectedValuePath = nameof(ComboBoxItem.Tag) };
        AutomationProperties.SetName(picker, Title);
        foreach (var slot in resolution.AvailableSlots)
            picker.Items.Add(new ComboBoxItem { Content = LanguageLabel(slot.LocaleCode), Tag = slot.LocaleCode });
        if (!resolution.SavedSlotUnavailable) picker.SelectedValue = resolution.EffectiveSlot.LocaleCode;
        build.IsEnabled = picker.SelectedIndex >= 0;
        picker.SelectionChanged += (_, _) => build.IsEnabled = picker.SelectedIndex >= 0;
        build.Click += (_, _) =>
        {
            if (picker.SelectedValue is not string locale) return;
            SelectedLocale = locale;
            DialogResult = true;
        };
        content.Children.Add(picker);
        layout.Children.Add(content);
        Content = layout;
    }

    internal static string LanguageLabel(string locale) => locale.Length == 0
        ? StudioStrings.L("اللغة الأصلية", "Original language")
        : PlayerLanguageWindow.NameFor(locale);
}
