using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Ssmcp.Windows;

public partial class MainWindow
{
    private const int PageSize = 4;
    private int page;
    private PublisherRoute[] visible = [];

    private void FitStage(object sender, SizeChangedEventArgs e) => ArrangeStage();

    private void ArrangeStage()
    {
        if (Launcher is null || ConsoleOutput is null) return;
        double height = Root.ActualHeight;
        TomlEditor.Height = Math.Clamp(height - 256, 248, 940);
        ConsoleOutput.Height = Math.Clamp(height - 384, 132, 820);
        LaunchToml.Height = Math.Clamp(height - 465, 70, 116);
        Overrides.Height = Math.Clamp(height - 480, 48, 66);

        bool live = routes.Count > 0;
        bool open = OptionsPanel.Visibility == Visibility.Visible;
        bool compact = live || open || AuthorizationBanner.Visibility == Visibility.Visible ||
            (activity.Count > 0 && Activity.Visibility == Visibility.Visible);
        int reserved = (activity.Count > 0 ? 55 : 0) + (ResetButton.Visibility == Visibility.Visible ? 34 : 0);
        double top = compact ? 12 : Math.Clamp((height - reserved - 310) / 2, 24, 380);
        Launcher.Margin = new Thickness(0, top, 0, 0);
        Launcher.MaxWidth = compact ? 960 : 620;
        LaunchTitle.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        Target.FontSize = compact ? 19 : 28;
        Address.Height = compact ? 46 : 60;
        ConnectButton.Height = compact ? 38 : 44;
        Grid.SetColumnSpan(Address, compact ? 1 : 2);
        Grid.SetRow(LaunchActions, compact ? 0 : 1);
        Grid.SetColumn(LaunchActions, compact ? 1 : 0);
        Grid.SetColumnSpan(LaunchActions, compact ? 1 : 2);
        LaunchActions.Margin = compact ? new Thickness(16, 0, 0, 0) : new Thickness(-12, 14, 0, 0);

        // Both the target list and the timeline divide this height into equal rows.
        var lane = Math.Clamp((height - reserved - 300) / PageSize, 52, 98);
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
    }

    private void DisplayMoment()
    {
        long? moment = Strip.Probe;
        foreach (var route in visible) route.Preview(moment);
        var selected = PublisherGrid.SelectedItem as PublisherRoute;
        var now = DateTime.Now;
        bool history = moment.HasValue;
        ProbeTime.Text = moment is long at ? now.AddMilliseconds(at - Environment.TickCount64).ToString("HH:mm:ss")
            : "拖动回看";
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
        if (show) Dispatcher.InvokeAsync(() => PageScroll.ScrollToBottom(), System.Windows.Threading.DispatcherPriority.Loaded);
    }
}
