namespace PipelineMonitor.Desktop;

using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using PipelineMonitor.AzureDevOps;
using PipelineMonitor.Desktop.ViewModels;

public partial class PreferencesWindow : Window
{
    private readonly MonitorViewModel _viewModel;
    private readonly CancellationTokenSource _lifetime = new();

    public PreferencesWindow(MonitorViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        _viewModel = viewModel;
        OrganizationInput.Text = viewModel.ConnectionOrganization;
        ProjectInput.Text = viewModel.ConnectionProject;
        Closed += (_, _) => _lifetime.Cancel();
    }

    private async void OnDone(object sender, RoutedEventArgs e)
    {
        try
        {
            ActiveInterval.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            IdleInterval.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            if (Validation.GetHasError(ActiveInterval) || Validation.GetHasError(IdleInterval))
            {
                throw new ArgumentException("Enter whole numbers for the polling intervals.");
            }
            await _viewModel.SavePreferencesAsync(_lifetime.Token);
            Close();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception) when (UiOperation.IsExpectedError(exception))
        {
            SettingsMessage.Text = exception.Message;
        }
    }

    private async void OnSaveConnection(object sender, RoutedEventArgs e)
    {
        ConnectionActions.IsEnabled = false;
        string token = TokenInput.Password;
        try
        {
            string organization = AzureDevOpsLink.NormalizeOrganization(OrganizationInput.Text);
            string project = ProjectInput.Text.Trim();
            SettingsMessage.Text = "Validating connection...";
            await _viewModel.Provider!.ValidateAccessAsync(organization, project, token, _lifetime.Token);
            await _viewModel.Credentials!.SaveAsync(organization, token, _lifetime.Token);
            _viewModel.ConnectionOrganization = organization;
            _viewModel.ConnectionProject = project;
            _viewModel.Engine!.RequestRefresh();
            SettingsMessage.Text = "Connection validated. PAT saved with DPAPI for this Windows user.";
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception) when (UiOperation.IsExpectedError(exception))
        {
            SettingsMessage.Text = exception.Message;
        }
        finally
        {
            TokenInput.Clear();
            ConnectionActions.IsEnabled = true;
        }
    }

    private async void OnDeleteConnection(object sender, RoutedEventArgs e)
    {
        try
        {
            await _viewModel.Credentials!.DeleteAsync(OrganizationInput.Text, _lifetime.Token);
            _viewModel.Engine!.RequestRefresh();
            TokenInput.Clear();
            SettingsMessage.Text = "PAT deleted. Existing selections remain, but this organization needs a new PAT to synchronize.";
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception) when (UiOperation.IsExpectedError(exception))
        {
            SettingsMessage.Text = exception.Message;
        }
    }
}
