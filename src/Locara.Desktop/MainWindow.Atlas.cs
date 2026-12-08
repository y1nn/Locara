using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Locara.Desktop;

public partial class MainWindow
{
    private GridLength transcriptWidth;

    private void MinimizeAtlas(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void MaximizeAtlas(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized)
            SystemCommands.RestoreWindow(this);
        else
            SystemCommands.MaximizeWindow(this);
    }

    private void CloseAtlas(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

    private void AtlasWindowStateChanged(object? sender, EventArgs e) => UpdateAtlasMaximizedMargin();

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        UpdateAtlasMaximizedMargin(newDpi);
    }

    private void UpdateAtlasMaximizedMargin(DpiScale? newDpi = null)
    {
        if (RootShellGrid == null) return;
        bool isMax = WindowState == WindowState.Maximized;
        WindowFrame.Margin = isMax ? MaximizedFrameInset(newDpi ?? VisualTreeHelper.GetDpi(this)) : new Thickness(0);
        WindowFrame.BorderThickness = new Thickness(isMax ? 0 : 1);
        CaptionButtons.Margin = new Thickness(0, 0, isMax ? 0 : 4, 0);
        foreach (Button button in CaptionButtons.Children)
            button.Height = isMax ? 54 : 32;
        MaximizeGlyph.Visibility = isMax ? Visibility.Collapsed : Visibility.Visible;
        RestoreGlyph.Visibility = isMax ? Visibility.Visible : Visibility.Collapsed;
    }

    private Thickness MaximizedFrameInset(DpiScale scale)
    {
        const int sizeFrameX = 32, sizeFrameY = 33, paddedBorder = 92;
        try
        {
            uint dpi = (uint)Math.Round(scale.PixelsPerInchX);
            int padding = GetSystemMetricsForDpi(paddedBorder, dpi);
            int x = GetSystemMetricsForDpi(sizeFrameX, dpi);
            int y = GetSystemMetricsForDpi(sizeFrameY, dpi);
            if (x > 0 && y > 0)
            {
                int frameX = x + padding, frameY = y + padding;
                var hwnd = new WindowInteropHelper(this).Handle;
                var monitor = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
                // The system can leave one frame pixel inside the work area at fractional DPI.
                if (GetWindowRect(hwnd, out var window) &&
                    GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref monitor))
                {
                    var workArea = monitor.WorkArea;
                    double left = Math.Clamp(workArea.Left - window.Left, 0, frameX) / scale.DpiScaleX;
                    double right = Math.Clamp(window.Right - workArea.Right, 0, frameX) / scale.DpiScaleX;
                    return new Thickness(FlowDirection == FlowDirection.RightToLeft ? right : left,
                        Math.Clamp(workArea.Top - window.Top, 0, frameY) / scale.DpiScaleY,
                        FlowDirection == FlowDirection.RightToLeft ? left : right,
                        Math.Clamp(window.Bottom - workArea.Bottom, 0, frameY) / scale.DpiScaleY);
                }
                return new Thickness(frameX / scale.DpiScaleX, frameY / scale.DpiScaleY,
                    frameX / scale.DpiScaleX, frameY / scale.DpiScaleY);
            }
        }
        catch (EntryPointNotFoundException) { }
        return SystemParameters.WindowResizeBorderThickness;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Bounds, WorkArea;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    private void AtlasHeaderSizeChanged(object sender, SizeChangedEventArgs e)
    {
        double width = e.NewSize.Width;
        bool compact = width < 1240;
        bool narrow = width < 1080;
        bool minimum = width < 990;
        SettingsLabel.Visibility = ThemeToggleText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        BrandLabel.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        EngineBadge.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        DashboardName.MaxWidth = minimum ? 55 : narrow ? 78 : compact ? 100 : 145;
        UpdateDot.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        UpdateAvailableBadge.Padding = new Thickness(narrow ? 4 : 8, 3, narrow ? 4 : 8, 3);
        UpdateAvailableBadgeText.MaxWidth = minimum ? 38 : compact ? 55 : 100;
        foreach (var button in new[] { NavLibrary, NavFiles, NavTranslation, NavEditor, NavPackages })
            button.Padding = new Thickness(minimum ? 4 : narrow ? 6 : 10, 6, minimum ? 4 : narrow ? 6 : 10, 6);
        if (latestUpdateResult?.LatestVersion is { } version)
            UpdateAtlasBadge(version.ToTagString());
    }

    private void UpdateAtlasBadge(string tag) =>
        UpdateAvailableBadgeText.Text = AtlasHeader.ActualWidth < 1240 ? tag : $"تحديث متاح · {tag}";

    private void ApprovalProgressChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ApprovalScale == null) return;
        double target = e.NewValue / 100;
        double current = ApprovalScale.ScaleX;
        ApprovalScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        ApprovalScale.ScaleX = target;
        if (SystemParameters.ClientAreaAnimation)
            ApprovalScale.BeginAnimation(ScaleTransform.ScaleXProperty,
                new DoubleAnimation(current, target, TimeSpan.FromMilliseconds(220)) { FillBehavior = FillBehavior.Stop });
    }

    private void ProgressPopupOpened(object? sender, EventArgs e) =>
        InputManager.Current.PreProcessInput += DismissProgressOnPillPress;

    private void ProgressPopupClosed(object? sender, EventArgs e) =>
        InputManager.Current.PreProcessInput -= DismissProgressOnPillPress;

    private void DismissProgressOnPillPress(object sender, PreProcessInputEventArgs e)
    {
        if (e.StagingItem.Input is not MouseButtonEventArgs { ChangedButton: MouseButton.Left } press ||
            press.RoutedEvent != Mouse.PreviewMouseDownEvent ||
            !new Rect(ProgressPill.RenderSize).Contains(press.GetPosition(ProgressPill)))
            return;

        // Consume this press before light-dismiss releases capture and routes it back to the toggle.
        e.Cancel();
        ProgressPill.IsChecked = false;
    }

    private static bool HasOpenOverlay(DependencyObject node)
    {
        if (node is ComboBox { IsDropDownOpen: true } or Popup { IsOpen: true }
            or MenuItem { IsSubmenuOpen: true } or Menu { IsKeyboardFocusWithin: true }
            or FrameworkElement { ContextMenu.IsOpen: true })
            return true;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            if (HasOpenOverlay(VisualTreeHelper.GetChild(node, i))) return true;
        return false;
    }

    private void AtlasHeroSizeChanged(object sender, SizeChangedEventArgs e)
    {
        double width = e.NewSize.Width, height = e.NewSize.Height;
        double radius = Math.Min(13, Math.Min(width / 2, height));
        var clip = new StreamGeometry();
        using (var path = clip.Open())
        {
            path.BeginFigure(new Point(0, height), true, true);
            path.LineTo(new Point(0, radius), true, false);
            var arc = new Size(radius, radius);
            path.ArcTo(new Point(radius, 0), arc, 0, false, SweepDirection.Clockwise, true, false);
            path.LineTo(new Point(width - radius, 0), true, false);
            path.ArcTo(new Point(width, radius), arc, 0, false, SweepDirection.Clockwise, true, false);
            path.LineTo(new Point(width, height), true, false);
        }
        clip.Freeze();
        ((UIElement)sender).Clip = clip;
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

    private void ReleaseViewChanged(object sender, RoutedEventArgs e)
    {
        if (ReleaseExportPanel == null) return;
        ReleaseFontPanel.Visibility = ReleaseFont.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ReleaseInstallPanel.Visibility = ReleaseInstall.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ReleaseExportPanel.Visibility = ReleaseExport.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ReleaseScroll.ScrollToTop();
    }
}

public sealed class StageStatusConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not string tag) return "";
        if (tag.Contains('!')) return "Warning";
        if (tag.Contains("نشط")) return "Active";
        if (tag.Contains("استئناف")) return "Resume";
        if (tag.Contains("مثبّت") || tag.Contains('✓')) return "Success";
        return "";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
