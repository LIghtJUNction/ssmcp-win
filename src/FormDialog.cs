using System.Windows;
using System.Windows.Controls;

namespace Ssmcp.Windows;

internal sealed class FormDialog : Window
{
    private readonly StackPanel fields = new();
    private readonly Button accept;

    public FormDialog(Window owner, string title, string description, string acceptText = "确定", string cancelText = "取消")
    {
        Owner = owner;
        Title = title;
        Width = 532;
        MaxHeight = Math.Max(410, owner.ActualHeight - 30);
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        SetResourceReference(StyleProperty, typeof(Window));

        var frame = new DockPanel { Margin = new Thickness(24, 22, 24, 20) };
        var footer = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 14, 0, 0),
            Margin = new Thickness(0, 6, 0, 0),
        };
        footer.SetResourceReference(Border.BorderBrushProperty, "Stroke");
        DockPanel.SetDock(footer, Dock.Bottom);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        accept = new Button { Content = acceptText, IsDefault = true, MinWidth = 96 };
        accept.SetResourceReference(StyleProperty, "Primary");
        accept.Click += (_, _) => DialogResult = true;
        buttons.Children.Add(accept);
        var cancel = new Button { Content = cancelText, IsCancel = true, MinWidth = 82, Margin = new Thickness(0) };
        cancel.SetResourceReference(StyleProperty, "Action");
        buttons.Children.Add(cancel);
        footer.Child = buttons;
        frame.Children.Add(footer);

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var badge = new Border { Margin = new Thickness(0, 2, 10, 0), VerticalAlignment = VerticalAlignment.Top };
        badge.SetResourceReference(StyleProperty, "StatusBadge");
        var badgeText = new TextBlock { Text = "确认" };
        badgeText.SetResourceReference(StyleProperty, "StatusBadgeText");
        badge.Child = badgeText;
        DockPanel.SetDock(badge, Dock.Left);
        header.Children.Add(badge);

        var heading = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap };
        heading.SetResourceReference(StyleProperty, "SectionTitle");
        header.Children.Add(heading);
        fields.Children.Add(header);

        if (description.Length > 0)
        {
            var detailCard = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 11, 14, 11),
                Margin = new Thickness(0, 0, 0, 14),
            };
            detailCard.SetResourceReference(Border.BackgroundProperty, "Surface");
            detailCard.SetResourceReference(Border.BorderBrushProperty, "Stroke");
            var detail = new TextBlock { Text = description, LineHeight = 20 };
            detail.SetResourceReference(StyleProperty, "Secondary");
            detailCard.Child = detail;
            fields.Children.Add(detailCard);
        }
        frame.Children.Add(new ScrollViewer
        {
            Content = fields,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 0, 0, 8),
        });
        Content = frame;
    }

    public TextBox TextField(string title, string text = "", bool multiline = false, string? picker = null)
    {
        var input = new TextBox { Text = text, AcceptsReturn = multiline, MinHeight = multiline ? 75 : 34 };
        if (multiline)
            input.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        AddLabel(title, input);
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 11) };
        void AddPicker(string caption, Action choose)
        {
            var browse = new Button { Content = caption, Margin = new Thickness(7, 0, 0, 0) };
            DockPanel.SetDock(browse, Dock.Right);
            browse.Click += (_, _) => choose();
            row.Children.Add(browse);
        }
        if (picker is "folder" or "both")
            AddPicker("选文件夹…", () =>
            {
                var folder = new Microsoft.Win32.OpenFolderDialog();
                if (folder.ShowDialog(this) == true)
                    input.Text = folder.FolderName;
            });
        if (picker is "file" or "both")
            AddPicker("选文件…", () =>
            {
                var file = new Microsoft.Win32.OpenFileDialog();
                if (file.ShowDialog(this) == true)
                    input.Text = file.FileName;
            });
        row.Children.Add(input);
        fields.Children.Add(row);
        return input;
    }

    public ComboBox Choices(string title, IEnumerable<object> choices, int index = 0)
    {
        var input = new ComboBox { ItemsSource = choices, SelectedIndex = index, MinHeight = 34, Margin = new Thickness(0, 0, 0, 11) };
        AddLabel(title, input);
        fields.Children.Add(input);
        return input;
    }

    public CheckBox Check(string title)
    {
        var input = new CheckBox { Content = title, Margin = new Thickness(0, 1, 0, 9) };
        fields.Children.Add(input);
        return input;
    }

    private void AddLabel(string title, Control target)
    {
        fields.Children.Add(new Label { Content = title, Target = target, Padding = new Thickness(0, 0, 0, 4) });
        System.Windows.Automation.AutomationProperties.SetName(target, title);
    }
}
