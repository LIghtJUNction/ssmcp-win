using System.Windows;
using System.Windows.Controls;

namespace Ssmcp.Windows;

internal sealed class FormDialog : Window
{
    private readonly StackPanel fields = new();
    private readonly Button accept;

    public FormDialog(Window owner, string title, string description, string acceptText = "确定")
    {
        Owner = owner;
        Title = title;
        Width = 510;
        MaxHeight = Math.Max(390, owner.ActualHeight - 30);
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        SetResourceReference(StyleProperty, typeof(Window));

        var frame = new DockPanel { Margin = new Thickness(24) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(buttons, Dock.Bottom);
        accept = new Button { Content = acceptText, IsDefault = true };
        accept.SetResourceReference(StyleProperty, "Primary");
        accept.Click += (_, _) => DialogResult = true;
        buttons.Children.Add(accept);
        var cancel = new Button { Content = "取消", IsCancel = true, MinWidth = 74 };
        cancel.SetResourceReference(StyleProperty, "Action");
        buttons.Children.Add(cancel);
        frame.Children.Add(buttons);

        var heading = new TextBlock { Text = title, Margin = new Thickness(0, 0, 0, 9) };
        heading.SetResourceReference(StyleProperty, "SectionTitle");
        fields.Children.Add(heading);
        if (description.Length > 0)
        {
            var detail = new TextBlock { Text = description, Margin = new Thickness(0, 0, 0, 14) };
            detail.SetResourceReference(StyleProperty, "Secondary");
            fields.Children.Add(detail);
        }
        frame.Children.Add(new ScrollViewer
        {
            Content = fields,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 0, 0, 13),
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
