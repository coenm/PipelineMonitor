namespace PipelineMonitor.Desktop;

using System.Windows;
using PipelineMonitor.Desktop.ViewModels;

public partial class AddPipelineWindow : Window
{
    public AddPipelineWindow(MonitorViewModel monitor, string initialQuery = "")
    {
        InitializeComponent();
        DataContext = new AddPipelineViewModel(monitor, initialQuery);
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
