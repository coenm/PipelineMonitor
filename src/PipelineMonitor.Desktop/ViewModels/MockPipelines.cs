namespace PipelineMonitor.Desktop.ViewModels;

using System;
using System.Collections.Generic;

public static class MockPipelines
{
    public static IReadOnlyList<PipelineViewModel> Create() =>
    [
        new(101, "Commerce API", "Northstar / Commerce", "main", "#20261130.12",
            RunState.WaitingForApproval, TimeSpan.FromMinutes(12),
            [
                Stage("Build", RunState.Succeeded, "02:14", "Application compiled and artifacts published.", "Restore dependencies", "Compile API", "Publish artifact"),
                Stage("Test", RunState.Succeeded, "04:38", "All 248 tests passed.", "Unit tests: 248 passed", "API contract checks: passed"),
                Stage("Staging", RunState.Succeeded, "02:08", "Deployment to staging completed.", "Deploy container", "Health check: healthy"),
                Stage("Production", RunState.WaitingForApproval, "Not started", "The production environment is waiting for a release manager. Approval actions are intentionally outside this monitor.", "Environment: production", "Required: 1 approval", "Approver group: Release managers"),
            ]),
        new(102, "Storefront web", "Northstar / Commerce", "feature/checkout", "#20261130.8",
            RunState.Running, TimeSpan.FromMinutes(5),
            [
                Stage("Build", RunState.Succeeded, "01:32", "Frontend bundle is ready.", "Install dependencies", "Build production bundle"),
                Stage("Unit tests", RunState.Running, "In progress", "Runs in parallel with Browser tests. Preview waits for both test stages.", "Unit tests: running", "Coverage: pending"),
                Stage("Browser tests", RunState.Running, "In progress", "Runs in parallel with Unit tests. Preview waits for both test stages.", "Chromium: running", "Firefox: running"),
                Stage("Preview", RunState.Queued, "Not started", "Waiting for both test stages.", "Deploy preview environment"),
            ]),
        new(103, "Platform infrastructure", "Northstar / Platform", "main", "#20261130.3",
            RunState.Failed, TimeSpan.FromMinutes(4),
            [
                Stage("Validate", RunState.Succeeded, "00:42", "Configuration validation passed.", "Format check", "Validate templates"),
                Stage("Plan", RunState.Failed, "03:18", "Mock error: the requested resource name is already in use. No live logs have been fetched.", "Initialize provider: passed", "Create plan: failed", "Error: resource name already exists"),
                Stage("Apply", RunState.Skipped, "Not started", "Skipped because Plan failed.", "Apply infrastructure changes"),
            ]),
        new(104, "Mobile backend", "Fabrikam / Apps", "release/2.4", "#20261130.6",
            RunState.Succeeded, TimeSpan.FromSeconds(487),
            [
                Stage("Build", RunState.Succeeded, "02:12", "Build completed.", "Compile services"),
                Stage("Test", RunState.Succeeded, "03:41", "All tests passed.", "Unit tests: passed", "Integration tests: passed"),
                Stage("Deploy", RunState.Succeeded, "02:14", "Release deployed successfully.", "Deploy application", "Smoke checks: passed"),
            ]),
        new(105, "Analytics ingestion", "Fabrikam / Data", "main", "#20261130.2",
            RunState.Queued, TimeSpan.Zero,
            [
                Stage("Build", RunState.Queued, "Not started", "Waiting for an available agent.", "Agent pool: data-workers"),
                Stage("Validate", RunState.Queued, "Not started", "Waiting for Build.", "Schema validation"),
                Stage("Deploy", RunState.Queued, "Not started", "Waiting for Validate.", "Deploy ingestion job"),
            ]),
        new(106, "Contract verification", "Northstar / Platform", "pull/184/merge", "#20261130.4",
            RunState.Cancelled, TimeSpan.FromSeconds(73),
            [
                Stage("Build", RunState.Succeeded, "00:48", "Build completed.", "Build test harness"),
                Stage("Verify", RunState.Cancelled, "00:25", "This sample run was cancelled.", "Consumer contract checks: cancelled"),
            ]),
        new(107, "Inventory worker", "Northstar / Commerce", "main", "#20261130.9",
            RunState.Running, TimeSpan.FromSeconds(54),
            [
                Stage("Build", RunState.Running, "In progress", "Compiling the sample worker.", "Restore dependencies", "Compile worker"),
                Stage("Test", RunState.Queued, "Not started", "Waiting for Build.", "Unit tests"),
            ]),
    ];

    private static StageViewModel Stage(string name, RunState state, string duration, string description, params string[] jobs)
        => new(name, state, duration, description, jobs);
}
