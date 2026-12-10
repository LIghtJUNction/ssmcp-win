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
        if (Stage is null || Composer is null || OptionsPanel is null || ConsoleOutput is null) return;
        bool active = routes.Count > 0;
        bool open = OptionsPanel.Visibility == Visibility.Visible;
        double h = Root.ActualHeight;
        bool row = active || (open && h < 707);
        TomlEditor.Height = Math.Clamp(h - 286, 275, 940);
        ConsoleOutput.Height = Math.Clamp(h - 417, 185, 820);
        double reserved = (activity.Count > 0 ? 53 : 0) +
            (ResetButton.Visibility == Visibility.Visible ? 33 : 0);
        double editingHeight = active ? 256 : row ? 0 : Math.Clamp(h - reserved -
            (UseInput.IsChecked == true ? 531 : 407), 166, 425);
        SceneHeight.Height = new GridLength(open ? editingHeight :
            active ? Math.Clamp(h - reserved - 323, 218, 626)
                   : Math.Clamp(h - reserved - 201, 305, 740));
        DestWidth.Width = new GridLength(active ? Math.Clamp(ActualWidth * .254, 219, 330)
            : Math.Clamp(ActualWidth * .358, 330, 455));
        Grid.SetColumn(Composer, row ? 0 : 1);
        Grid.SetColumnSpan(Composer, row ? 2 : 1);
        Grid.SetRow(Composer, row ? 2 : 0);
        Composer.Margin = row ? new Thickness(0, 8, 0, 0) : new Thickness(26, 0, 6, 0);
        LaunchTitle.Visibility = row ? Visibility.Collapsed : Visibility.Visible;
        Address.Height = row ? 52 : 62;
        Target.FontSize = row ? 20 : 28;
        Grid.SetColumnSpan(Address, row ? 1 : 2);
        Grid.SetRow(LaunchActions, row ? 1 : 2);
        Grid.SetColumn(LaunchActions, row ? 1 : 0);
        Grid.SetColumnSpan(LaunchActions, row ? 1 : 2);
        LaunchActions.Margin = row ? new Thickness(20, 0, 0, 0) : new Thickness(-9, 18, 0, 0);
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
        PublisherGrid.Visibility = TimeBar.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        JournalPane.Visibility = activity.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        int pages = Math.Max(1, (routes.Count + PageSize - 1) / PageSize);
        page = Math.Min(page, pages - 1);
        Pagination.Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed;
        PageIndex.Text = $"{page + 1} / {pages}";
        var next = routes.Skip(page * PageSize).Take(PageSize).ToArray();
        if (!visible.SequenceEqual(next))
        {
            Strip.Value = 0;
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
            : Strip.IsMouseOver ? "按住回看" : "现在";
        PublisherCount.Text = history ? $"回看  {ProbeTime.Text}" : routes.Count == 0 ? "未发布" :
            $"{routes.Count(r => r.State == RouteState.Online)} / {routes.Count}  已连接";
        var index = PublisherGrid.SelectedIndex;
        var count = selected is null ? 0 : routes.Count(r => r.Job == selected.Job);
        StopRoute.Content = count > 1 ? $"停止 {count} 条线路" : "停止进程";
        bool impact = selected != null && !history && (StopRoute.IsMouseOver || StopRoute.IsKeyboardFocused);
        int mask = index < 0 ? 0 : 1 << index;
        if (impact)
            for (int i = 0; i < visible.Length; i++)
                if (visible[i].Job == selected!.Job) mask |= 1 << i;
        Strip.SetRoutes(visible.Select(r => r.History).ToArray(), mask);
        Field.Show(visible.Select(r => r.DisplayState).ToArray(), mask, history);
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
        if (show) Dispatcher.InvokeAsync(() => PageScroll.ScrollToBottom(), System.Windows.Threading.DispatcherPriority.Loaded);
    }
}
