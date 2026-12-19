using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Ssmcp.Windows;

public partial class MainWindow
{
    private const int PageSize = 4;
    private int page;
    private bool adding;
    private PublisherRoute[] visible = [];

    private void FitStage(object sender, SizeChangedEventArgs e) => ArrangeStage();

    internal void InvalidateTimelineAppearance() => Strip.InvalidateVisual();

    private void FocusTarget()
    {
        Target.Focus();
        if (Target.Template.FindName("PART_EditableTextBox", Target) is TextBox field)
            field.SelectAll();
    }

    private void ToggleLauncher(object sender, RoutedEventArgs e)
    {
        if (adding) CloseTools();
        adding = !adding;
        ArrangeStage();
        if (adding)
        {
            Reveal(Launcher);
            FocusTarget();
            PageScroll.ScrollToTop();
        }
        else AddTarget.Focus();
    }

    private void CloseTools()
    {
        LaunchMenu.IsOpen = false;
        if (OptionsPanel.Visibility == Visibility.Visible) ToggleOptions(this, new RoutedEventArgs());
    }

    private void ToggleTools(object sender, RoutedEventArgs e) => LaunchMenu.IsOpen = !LaunchMenu.IsOpen;

    private void LaunchMenuOpened(object? sender, EventArgs e)
    {
        ToolsButton.SetResourceReference(Control.ForegroundProperty, "Accent");
        LoginMode.Focus();
    }

    private void LaunchMenuClosed(object? sender, EventArgs e)
        => ToolsButton.SetResourceReference(Control.ForegroundProperty, "Muted");

    private void LaunchMenuKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Escape || LoginMode.IsDropDownOpen) return;
        LaunchMenu.IsOpen = false;
        ToolsButton.Focus();
        e.Handled = true;
    }

    private void ArrangeStage()
    {
        if (Launcher is null || ConsoleOutput is null) return;
        double height = Root.ActualHeight;
        TomlEditor.Height = Math.Clamp(height - 256, 248, 940);
        ConsoleOutput.Height = Math.Clamp(height - 384, 132, 820);
        LaunchToml.Height = Math.Clamp(height - 465, 70, 116);
        Overrides.Height = Math.Clamp(height - 480, 48, 66);

        bool live = routes.Count > 0;
        bool show = !live || adding;
        bool simple = !live && OptionsPanel.Visibility != Visibility.Visible &&
            AuthorizationBanner.Visibility != Visibility.Visible &&
            (activity.Count == 0 || Activity.Visibility != Visibility.Visible);
        int reserved = (activity.Count > 0 ? 52 : 0) + (show && ResetButton.Visibility == Visibility.Visible ? 36 : 0);
        Launcher.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Mark.Visibility = simple ? Visibility.Visible : Visibility.Collapsed;
        Launcher.MaxWidth = simple ? 536 : 744;
        Address.Height = simple ? 64 : 56;
        ConnectButton.Width = ConnectButton.Height = simple ? 44 : 38;
        Launcher.Margin = new Thickness(0, simple ? Math.Max(16, (height - reserved - 372) / 2) : 8, 0, 0);
        string caption = adding ? "收起" : "添加目标";
        if (AddCaption.Text != caption)
        {
            AddCaption.Text = caption;
            AddTarget.ToolTip = adding ? "收起  Esc" : "添加目标  Ctrl+N";
            AddIcon.Data = Geometry.Parse(adding ? "M4 10 H16" : "M4 10 H16 M10 4 V16");
        }

        // Use a shared row height so a point on the plot always matches the adjacent target.
        double lane = Math.Clamp((height - reserved - (adding ? 290 : 228)) / PageSize, 48, 74);
        double top = adding || AuthorizationBanner.Visibility == Visibility.Visible || Activity.Visibility == Visibility.Visible
            ? 20 : Math.Clamp((height - reserved - 275 - visible.Length * lane) / 2, 12, 145);
        Stage.Margin = new Thickness(0, top, 0, 0);
        SceneHeight.Height = new GridLength(visible.Length * Math.Floor(lane));
    }

    private void NextPage(object sender, RoutedEventArgs e) => MovePage(1);
    private void PreviousPage(object sender, RoutedEventArgs e) => MovePage(-1);

    private void MovePage(int delta)
    {
        int pages = Math.Max(1, (routes.Count + PageSize - 1) / PageSize);
        page = (page + pages + delta) % pages;
        UpdatePublishers();
    }

    private void UpdatePublishers()
    {
        bool active = routes.Count > 0;
        if (!active) adding = false;
        bool first = active && Stage.Visibility != Visibility.Visible;
        Stage.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        JournalPane.Visibility = activity.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        int pages = Math.Max(1, (routes.Count + PageSize - 1) / PageSize);
        page = Math.Min(page, pages - 1);
        Pagination.Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed;
        PageIndex.Text = $"{page + 1} / {pages}";
        var next = routes.Skip(page * PageSize).Take(PageSize).ToArray();
        if (!visible.SequenceEqual(next))
        {
            Strip.ResetProbe();
            var selected = PublisherGrid.SelectedItem;
            visible = next;
            PublisherGrid.ItemsSource = next;
            if (selected is PublisherRoute item && next.Contains(item)) PublisherGrid.SelectedItem = item;
        }
        ArrangeStage();
        DisplayMoment();
        if (first) Reveal(Stage);
    }

    private void DisplayMoment()
    {
        long? moment = Strip.Probe;
        foreach (var route in visible) route.Preview(moment);
        var selected = PublisherGrid.SelectedItem as PublisherRoute;
        var now = DateTime.Now;
        bool history = moment.HasValue;
        ProbeTime.Text = moment is long at ? now.AddMilliseconds(at - Environment.TickCount64).ToString("HH:mm:ss")
            : "";
        PublisherCount.Text = history ? "回看中" :
            $"{routes.Count(r => r.State == RouteState.Online)} / {routes.Count}  已连接";
        var index = PublisherGrid.SelectedIndex;
        var count = selected is null ? 0 : routes.Count(r => r.Job == selected.Job);
        StopRoute.Content = count > 1 ? $"停止 {count} 条线路" : "停止进程";
        bool impact = selected != null && !history && (StopRoute.IsMouseOver || StopRoute.IsKeyboardFocused);
        int mask = index < 0 ? 0 : 1 << index;
        if (impact)
            for (int i = 0; i < visible.Length; i++)
                if (visible[i].Job == selected!.Job) mask |= 1 << i;
        Strip.SetRoutes(visible.Select(r => r.DisplayHistory).ToArray(), mask);
        StopRoute.Visibility = selected is null || history ? Visibility.Collapsed : Visibility.Visible;
        ProcessInfo.Text = selected is null ? "" :
            $"PID {selected.Job.Pid}";
    }

    private void CheckTruncation(object sender, RoutedEventArgs e)
    {
        var label = (TextBlock)sender;
        var full = new TextBlock { Text = label.Text, FontSize = label.FontSize,
            FontWeight = label.FontWeight, FontFamily = label.FontFamily };
        full.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        label.ToolTip = full.DesiredSize.Width > label.ActualWidth + 1 ? label.Text : null;
    }

    private void PreviewImpact(object sender, RoutedEventArgs e) => DisplayMoment();

    private void ToggleJournal(object sender, RoutedEventArgs e)
    {
        bool show = Activity.Visibility != Visibility.Visible;
        Activity.Visibility = ClearLog.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        LogArrow.Data = Geometry.Parse(show ? "M5 7 L10 12 15 7" : "M7 5 L12 10 7 15");
        ArrangeStage();
        if (show) Reveal(Activity);
        if (show) Dispatcher.InvokeAsync(() => PageScroll.ScrollToBottom(), System.Windows.Threading.DispatcherPriority.Loaded);
    }
}
