namespace PipelineMonitor.Desktop;

using System.Windows;
using PipelineMonitor.Desktop.ViewModels;

public partial class RunLimitWindow : Window
{
    public int? Limit { get; private set; }

    public RunLimitWindow(PipelineGroupViewModel group)
    {
        InitializeComponent();
        DataContext = group;
        LimitInput.Text = group.VisibleRunLimit?.ToString() ?? "";
        LimitInput.SelectAll();
    }

    private void OnApply(object sender, RoutedEventArgs e)
    {
        string text = LimitInput.Text.Trim();
        if (text.Length == 0)
        {
            Limit = null;
        }
        else if (int.TryParse(text, out int limit) && limit > 0)
        {
            Limit = limit;
        }
        else
        {
            Message.Text = "Enter a positive whole number, or leave the field blank.";
            LimitInput.Focus();
            return;
        }
        DialogResult = true;
    }
}
