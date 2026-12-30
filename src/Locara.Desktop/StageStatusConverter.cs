using System.Globalization;
using System.Windows.Data;

namespace Locara.Desktop;

public sealed class StageStatusConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not string tag) return "";
        if (tag.Contains('!')) return "Warning";
        if (tag.Contains(StudioStrings.L("نشط", "Active"))) return "Active";
        if (tag.Contains(StudioStrings.L("استئناف", "Resume"))) return "Resume";
        if (tag.Contains(StudioStrings.L("مثبّت", "Installed")) || tag.Contains('✓')) return "Success";
        return "";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
