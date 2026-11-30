namespace PipelineMonitor.Desktop.ViewModels;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;

public sealed class AddPipelineViewModel : ObservableObject
{
    private readonly MonitorViewModel _monitor;
    private readonly IReadOnlyList<PipelineViewModel> _catalog = MockPipelines.Create();
    private string _query = string.Empty;
    private PipelineViewModel? _selectedSample;
    private bool _onlyThisRun;
    private string _message = string.Empty;

    public AddPipelineViewModel(MonitorViewModel monitor, string initialQuery = "")
    {
        _monitor = monitor;
        Query = initialQuery.Trim();
        _selectedSample = Matches.FirstOrDefault();
        AddCommand = new DelegateCommand(_ => Add());
    }

    public ICommand AddCommand { get; }
    public IReadOnlyList<PipelineViewModel> Matches => _catalog.Where(pipeline =>
        Query.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? string.Equals(pipeline.SampleLink, Query.Trim(), StringComparison.OrdinalIgnoreCase)
            : $"{pipeline.Name} {pipeline.Project}".Contains(Query, StringComparison.OrdinalIgnoreCase)).ToList();

    public string Query
    {
        get => _query;
        set
        {
            if (SetProperty(ref _query, value))
            {
                OnPropertyChanged(nameof(Matches));
                SelectedSample = Matches.FirstOrDefault();
                Message = Matches.Count == 0 ? "No sample matches. Only the built-in demo names and links work; no API request was made." : string.Empty;
            }
        }
    }

    public PipelineViewModel? SelectedSample
    {
        get => _selectedSample;
        set => SetProperty(ref _selectedSample, value);
    }

    public bool OnlyThisRun
    {
        get => _onlyThisRun;
        set => SetProperty(ref _onlyThisRun, value);
    }

    public string Message
    {
        get => _message;
        private set => SetProperty(ref _message, value);
    }

    private void Add()
    {
        Message = SelectedSample is null
            ? "Select a sample pipeline first."
            : _monitor.AddSample(SelectedSample, OnlyThisRun);
    }
}
