namespace PipelineMonitor.Desktop.ViewModels;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PipelineMonitor.Core;

public sealed class AddDevOpsPipelineViewModel : ObservableObject
{
    private readonly MonitorViewModel _monitor;
    private PipelineReference? _selectedPipeline;
    private IReadOnlyList<PipelineReference> _matches = [];
    private IReadOnlyList<RunSnapshot> _runs = [];
    private RunSnapshot? _selectedRun;
    private bool _onlyThisRun;
    private string? _continuationToken;
    private string _organization = string.Empty;
    private string _project = string.Empty;
    private string _query = string.Empty;

    public AddDevOpsPipelineViewModel(MonitorViewModel monitor, string initialQuery)
    {
        _monitor = monitor;
        Organization = monitor.ConnectionOrganization;
        Project = monitor.ConnectionProject;
        Query = initialQuery.Trim();
    }

    public string Organization
    {
        get => _organization;
        set { if (SetProperty(ref _organization, value)) { InvalidateSearch(); } }
    }
    public string Project
    {
        get => _project;
        set { if (SetProperty(ref _project, value)) { InvalidateSearch(); } }
    }
    public string Query
    {
        get => _query;
        set { if (SetProperty(ref _query, value)) { InvalidateSearch(); } }
    }
    public string Branch { get; set; } = string.Empty;
    public IReadOnlyList<PipelineReference> Matches { get => _matches; private set => SetProperty(ref _matches, value); }
    public IReadOnlyList<RunSnapshot> Runs { get => _runs; private set => SetProperty(ref _runs, value); }
    public RunSnapshot? SelectedRun { get => _selectedRun; set => SetProperty(ref _selectedRun, value); }
    public bool OnlyThisRun { get => _onlyThisRun; set => SetProperty(ref _onlyThisRun, value); }
    public bool HasMore => _continuationToken is not null;
    private void InvalidateSearch()
    {
        _continuationToken = null;
        Matches = [];
        SelectedPipeline = null;
        OnPropertyChanged(nameof(HasMore));
    }
    public PipelineReference? SelectedPipeline
    {
        get => _selectedPipeline;
        set
        {
            if (SetProperty(ref _selectedPipeline, value))
            {
                Runs = [];
                SelectedRun = null;
            }
        }
    }

    public async Task SearchAsync(bool more, CancellationToken cancellationToken)
    {
        IPipelineProvider provider = _monitor.Provider ?? throw new InvalidOperationException("Azure DevOps is not available in demo mode.");
        if (!more)
        {
            Matches = [];
            SelectedPipeline = null;
            _continuationToken = null;
            OnPropertyChanged(nameof(HasMore));
        }
        if (Query.Contains("://", StringComparison.Ordinal))
        {
            ResolvedPipeline resolved = await provider.ResolveAsync(Query, cancellationToken);
            Matches = [resolved.Pipeline];
            SelectedPipeline = resolved.Pipeline;
            OnlyThisRun = resolved.RunId is not null;
            if (resolved.RunId is int id)
            {
                Runs = [await provider.GetRunAsync(resolved.Pipeline, id, cancellationToken)];
                SelectedRun = Runs[0];
                OnlyThisRun = true;
            }
        }
        else
        {
            SearchPage page = await provider.SearchAsync(Organization.Trim(), Project.Trim(), Query, more ? _continuationToken : null, cancellationToken);
            Matches = Matches.Concat(page.Pipelines).DistinctBy(pipeline => pipeline.Key).ToArray();
            _continuationToken = page.ContinuationToken;
            SelectedPipeline ??= Matches.FirstOrDefault();
            OnPropertyChanged(nameof(HasMore));
        }
    }

    public async Task LoadRunsAsync(CancellationToken cancellationToken)
    {
        PipelineReference pipeline = SelectedPipeline ?? throw new ArgumentException("Select a pipeline first.");
        Runs = await _monitor.Provider!.ListRunsAsync(pipeline, null, cancellationToken);
        SelectedRun = null;
        OnlyThisRun = true;
    }

    public async Task AddAsync(CancellationToken cancellationToken)
    {
        PipelineReference pipeline = SelectedPipeline ?? throw new ArgumentException("Select a pipeline first.");
        if (OnlyThisRun && SelectedRun is null)
        {
            throw new ArgumentException("Load recent runs and explicitly select the run to follow, or paste a run link.");
        }
        if (OnlyThisRun && SelectedRun!.Pipeline.Key != pipeline.Key)
        {
            throw new ArgumentException("The selected run belongs to a different pipeline.");
        }
        await _monitor.Engine!.AddAsync(new Watch(pipeline, OnlyThisRun ? SelectedRun!.Id : null, OnlyThisRun ? "" : Branch.Trim()), cancellationToken);
        _monitor.ConnectionOrganization = pipeline.Organization;
        _monitor.ConnectionProject = pipeline.Project;
        await _monitor.RefreshAsync(cancellationToken);
    }
}
