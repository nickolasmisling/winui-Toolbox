using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Toolbox.Extension.AiMcpStudio.Core;

public sealed class WorkflowStep
{
    public string CommandId { get; set; } = string.Empty;
    public string? ArgJson { get; set; }
    public bool StopOnFailure { get; set; } = true;
}

public sealed class WorkflowProfile
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public List<WorkflowStep> Steps { get; set; } = new();
}

public sealed record WorkflowPreflightIssue(int StepIndex, string CommandId, string Reason);

public sealed record WorkflowPreflightReport(bool CanRun, IReadOnlyList<WorkflowPreflightIssue> Issues);

public sealed record WorkflowStepResult(
    int StepIndex,
    string CommandId,
    string Status,
    long DurationMs,
    string? Message = null);

public sealed record WorkflowRunResult(
    bool Succeeded,
    bool StoppedEarly,
    bool Cancelled,
    IReadOnlyList<WorkflowStepResult> StepResults);

public sealed class WorkflowProfileService
{
    private readonly IActionHost _actionHost;
    private readonly SecurityPolicy _policy;
    private readonly AuditLogService _auditLog;
    private readonly Func<string?>? _loadJson;
    private readonly Action<string>? _saveJson;
    private readonly List<WorkflowProfile> _profiles = new();
    private readonly object _gate = new();

    public WorkflowProfileService(
        IActionHost actionHost,
        SecurityPolicy policy,
        AuditLogService auditLog,
        Func<string?>? loadJson = null,
        Action<string>? saveJson = null)
    {
        _actionHost = actionHost ?? throw new ArgumentNullException(nameof(actionHost));
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
        _auditLog = auditLog ?? throw new ArgumentNullException(nameof(auditLog));
        _loadJson = loadJson;
        _saveJson = saveJson;

        LoadOrSeedDefaults();
    }

    public IReadOnlyList<WorkflowProfile> GetProfiles()
    {
        lock (_gate)
        {
            return _profiles.Select(CloneProfile).ToArray();
        }
    }

    public WorkflowProfile? GetProfile(string id)
    {
        lock (_gate)
        {
            WorkflowProfile? found = _profiles.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            return found is null ? null : CloneProfile(found);
        }
    }

    public void SaveProfile(WorkflowProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.Id))
        {
            profile.Id = Guid.NewGuid().ToString("N")[..8];
        }

        lock (_gate)
        {
            int idx = _profiles.FindIndex(p => p.Id.Equals(profile.Id, StringComparison.OrdinalIgnoreCase));
            WorkflowProfile copy = CloneProfile(profile);
            if (idx >= 0)
            {
                _profiles[idx] = copy;
            }
            else
            {
                _profiles.Add(copy);
            }
            PersistLocked();
        }
    }

    public bool DeleteProfile(string id)
    {
        lock (_gate)
        {
            int removed = _profiles.RemoveAll(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (removed > 0)
            {
                PersistLocked();
                return true;
            }
            return false;
        }
    }

    public WorkflowPreflightReport Preflight(WorkflowProfile profile)
    {
        var issues = new List<WorkflowPreflightIssue>();
        if (profile.Steps.Count == 0)
        {
            issues.Add(new WorkflowPreflightIssue(-1, string.Empty, "Workflow has no steps."));
            return new WorkflowPreflightReport(false, issues);
        }

        for (int i = 0; i < profile.Steps.Count; i++)
        {
            WorkflowStep step = profile.Steps[i];
            if (string.IsNullOrWhiteSpace(step.CommandId))
            {
                issues.Add(new WorkflowPreflightIssue(i, string.Empty, "Step commandId is empty."));
                continue;
            }

            if (_actionHost.DescribeAction(step.CommandId) is null)
            {
                issues.Add(new WorkflowPreflightIssue(i, step.CommandId, $"Command '{step.CommandId}' is not registered."));
            }

            if (_policy.IsDenied(step.CommandId, out string? rule))
            {
                issues.Add(new WorkflowPreflightIssue(i, step.CommandId, $"Blocked by deny-list rule '{rule}'."));
            }

            if (!string.IsNullOrWhiteSpace(step.ArgJson))
            {
                try
                {
                    using JsonDocument _ = JsonDocument.Parse(step.ArgJson);
                }
                catch (JsonException ex)
                {
                    issues.Add(new WorkflowPreflightIssue(i, step.CommandId, $"Invalid JSON arg: {ex.Message}"));
                }
            }
        }

        return new WorkflowPreflightReport(issues.Count == 0, issues);
    }

    public async Task<WorkflowRunResult> RunAsync(
        WorkflowProfile profile,
        CancellationToken ct,
        Action<WorkflowStepResult>? onStepUpdated = null)
    {
        WorkflowPreflightReport preflight = Preflight(profile);
        if (!preflight.CanRun)
        {
            var preflightResults = preflight.Issues
                .Select(i => new WorkflowStepResult(i.StepIndex, i.CommandId, "PreflightFailed", 0, i.Reason))
                .ToArray();
            return new WorkflowRunResult(false, true, false, preflightResults);
        }

        var results = new List<WorkflowStepResult>();
        bool allSucceeded = true;
        bool stoppedEarly = false;
        bool cancelled = false;

        for (int i = 0; i < profile.Steps.Count; i++)
        {
            if (ct.IsCancellationRequested)
            {
                cancelled = true;
                allSucceeded = false;
                var cancelledStep = new WorkflowStepResult(i, profile.Steps[i].CommandId, "Cancelled", 0, "Cancelled before step started.");
                results.Add(cancelledStep);
                onStepUpdated?.Invoke(cancelledStep);
                break;
            }

            WorkflowStep step = profile.Steps[i];
            var running = new WorkflowStepResult(i, step.CommandId, "Running", 0, null);
            onStepUpdated?.Invoke(running);

            var sw = Stopwatch.StartNew();
            ActionInvokeResult invokeResult = await _actionHost.InvokeAsync(step.CommandId, step.ArgJson, ct).ConfigureAwait(false);
            sw.Stop();
            long elapsed = invokeResult.DurationMs > 0 ? invokeResult.DurationMs : sw.ElapsedMilliseconds;

            _auditLog.Record("Workflow", step.CommandId, step.ArgJson, invokeResult.Status, elapsed, invokeResult.ErrorMessage);

            var stepResult = new WorkflowStepResult(
                i,
                step.CommandId,
                invokeResult.Succeeded ? "Succeeded" : (ct.IsCancellationRequested ? "Cancelled" : "Failed"),
                elapsed,
                invokeResult.Succeeded ? invokeResult.ResultJson : invokeResult.ErrorMessage);

            results.Add(stepResult);
            onStepUpdated?.Invoke(stepResult);

            if (!invokeResult.Succeeded)
            {
                allSucceeded = false;
                if (ct.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }
                if (step.StopOnFailure)
                {
                    stoppedEarly = true;
                    break;
                }
            }
        }

        return new WorkflowRunResult(allSucceeded, stoppedEarly, cancelled, results);
    }

    public static List<WorkflowProfile> CreateStarterProfiles() => new()
    {
        new WorkflowProfile
        {
            Id = "explore-convert",
            Name = "Explore & Convert Data",
            Description = "Open File Explorer, JSON Schema Builder, and Data Studio Converter.",
            Steps = new List<WorkflowStep>
            {
                new() { CommandId = "fileExplorer.openTab", StopOnFailure = true },
                new() { CommandId = "jsonSchema.newBuilder", StopOnFailure = true },
                new() { CommandId = "dataStudio.openConverter", StopOnFailure = true }
            }
        },
        new WorkflowProfile
        {
            Id = "schema-docs",
            Name = "Schema & Docs Flow",
            Description = "Open JSON Schema Builder followed by Markdown Studio.",
            Steps = new List<WorkflowStep>
            {
                new() { CommandId = "jsonSchema.newBuilder", StopOnFailure = true },
                new() { CommandId = "markdownStudio.openStudio", StopOnFailure = true }
            }
        },
        new WorkflowProfile
        {
            Id = "workbench-tour",
            Name = "Full Workbench Tour",
            Description = "Open File Explorer, Data Studio Converter, and Markdown Studio.",
            Steps = new List<WorkflowStep>
            {
                new() { CommandId = "fileExplorer.openTab", StopOnFailure = false },
                new() { CommandId = "dataStudio.openConverter", StopOnFailure = false },
                new() { CommandId = "markdownStudio.openStudio", StopOnFailure = false }
            }
        }
    };

    private void LoadOrSeedDefaults()
    {
        string? raw = null;
        try { raw = _loadJson?.Invoke(); } catch { /* ignore */ }

        if (!string.IsNullOrWhiteSpace(raw))
        {
            try
            {
                List<WorkflowProfile>? loaded = JsonSerializer.Deserialize<List<WorkflowProfile>>(raw);
                if (loaded is { Count: > 0 })
                {
                    _profiles.AddRange(loaded);
                    return;
                }
            }
            catch
            {
                // Fall back to starter profiles if persisted JSON is corrupt.
            }
        }

        _profiles.AddRange(CreateStarterProfiles());
    }

    private void PersistLocked()
    {
        if (_saveJson is null) return;
        try
        {
            string json = JsonSerializer.Serialize(_profiles, new JsonSerializerOptions { WriteIndented = true });
            _saveJson(json);
        }
        catch
        {
            // Ignore persistence errors in headless or read-only environments.
        }
    }

    private static WorkflowProfile CloneProfile(WorkflowProfile src) => new()
    {
        Id = src.Id,
        Name = src.Name,
        Description = src.Description,
        Steps = src.Steps.Select(s => new WorkflowStep
        {
            CommandId = s.CommandId,
            ArgJson = s.ArgJson,
            StopOnFailure = s.StopOnFailure
        }).ToList()
    };
}
