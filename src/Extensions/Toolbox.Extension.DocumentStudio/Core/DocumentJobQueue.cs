using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Toolbox.Extension.DocumentStudio.Core;

/// <summary>
/// Async document job queue with bounded concurrency (1–2), per-job cancellation,
/// progress callbacks, bounded 200-job history, and summary persistence delegate.
/// </summary>
public sealed class DocumentJobQueue : IDisposable
{
    public const int MaxHistory = 200;

    private readonly SemaphoreSlim _gate;
    private readonly object _historyLock = new();
    private readonly List<DocumentJob> _jobs = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _activeTokens = new();
    private readonly Action<IReadOnlyList<DocumentJobSummary>>? _persistSummaries;

    public DocumentJobQueue(
        int maxConcurrency = 2,
        Action<IReadOnlyList<DocumentJobSummary>>? persistSummaries = null)
    {
        int clamped = Math.Clamp(maxConcurrency, 1, 2);
        _gate = new SemaphoreSlim(clamped, clamped);
        _persistSummaries = persistSummaries;
    }

    public event Action<DocumentJob>? JobUpdated;

    public IReadOnlyList<DocumentJob> GetJobsSnapshot()
    {
        lock (_historyLock)
        {
            return _jobs.ToArray();
        }
    }

    public void LoadHistory(IEnumerable<DocumentJobSummary>? summaries)
    {
        if (summaries is null) return;
        lock (_historyLock)
        {
            foreach (DocumentJobSummary s in summaries)
            {
                if (_jobs.Any(j => j.Id == s.Id)) continue;
                _jobs.Add(new DocumentJob
                {
                    Id = s.Id,
                    Kind = s.Kind,
                    Title = s.Title,
                    SourcePath = s.SourcePath,
                    TargetKind = s.TargetKind,
                    ExtractionMethod = s.ExtractionMethod,
                    Status = s.Status == DocumentJobStatus.Running || s.Status == DocumentJobStatus.Queued
                        ? DocumentJobStatus.Cancelled
                        : s.Status,
                    Progress = s.Status == DocumentJobStatus.Succeeded ? 100 : 0,
                    StatusMessage = s.Status.ToString(),
                    ResultPath = s.ResultPath,
                    Error = s.Error,
                    CreatedUtc = s.CreatedUtc,
                    StartedUtc = s.StartedUtc,
                    CompletedUtc = s.CompletedUtc
                });
            }

            TrimHistoryLocked();
        }
    }

    public Task<DocumentJob> EnqueueAsync(
        DocumentJob job,
        Func<IProgress<(int Percent, string Message)>, CancellationToken, Task> work)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(work);

        var cts = new CancellationTokenSource();
        _activeTokens[job.Id] = cts;

        lock (_historyLock)
        {
            _jobs.Insert(0, job);
            TrimHistoryLocked();
        }

        NotifyUpdated(job);

        return Task.Run(async () =>
        {
            try
            {
                await _gate.WaitAsync(cts.Token).ConfigureAwait(false);
                try
                {
                    cts.Token.ThrowIfCancellationRequested();
                    job.Status = DocumentJobStatus.Running;
                    job.StartedUtc = DateTime.UtcNow;
                    job.Progress = 5;
                    job.StatusMessage = "Running...";
                    NotifyUpdated(job);

                    var progress = new Progress<(int Percent, string Message)>(update =>
                    {
                        job.Progress = Math.Clamp(update.Percent, 0, 100);
                        job.StatusMessage = update.Message;
                        NotifyUpdated(job);
                    });

                    await work(progress, cts.Token).ConfigureAwait(false);

                    job.Status = DocumentJobStatus.Succeeded;
                    job.Progress = 100;
                    job.StatusMessage = "Completed";
                    job.CompletedUtc = DateTime.UtcNow;
                }
                finally
                {
                    _gate.Release();
                }
            }
            catch (OperationCanceledException)
            {
                job.Status = DocumentJobStatus.Cancelled;
                job.StatusMessage = "Cancelled";
                job.CompletedUtc = DateTime.UtcNow;
            }
            catch (Exception ex)
            {
                job.Status = DocumentJobStatus.Failed;
                job.Error = ex.Message;
                job.StatusMessage = "Failed";
                job.CompletedUtc = DateTime.UtcNow;
            }
            finally
            {
                if (_activeTokens.TryRemove(job.Id, out CancellationTokenSource? removed))
                {
                    removed.Dispose();
                }

                PersistSummaries();
                NotifyUpdated(job);
            }

            return job;
        });
    }

    public bool Cancel(string jobId)
    {
        if (_activeTokens.TryGetValue(jobId, out CancellationTokenSource? cts))
        {
            try
            {
                cts.Cancel();
                return true;
            }
            catch
            {
                return false;
            }
        }
        return false;
    }

    public void CancelAll()
    {
        foreach (CancellationTokenSource cts in _activeTokens.Values)
        {
            try
            {
                cts.Cancel();
            }
            catch
            {
                // Ignore already-disposed CTS during shutdown.
            }
        }
    }

    private void NotifyUpdated(DocumentJob job)
    {
        JobUpdated?.Invoke(job);
    }

    private void TrimHistoryLocked()
    {
        if (_jobs.Count > MaxHistory)
        {
            _jobs.RemoveRange(MaxHistory, _jobs.Count - MaxHistory);
        }
    }

    private void PersistSummaries()
    {
        if (_persistSummaries is null) return;

        List<DocumentJobSummary> summaries;
        lock (_historyLock)
        {
            summaries = _jobs.Select(j => new DocumentJobSummary
            {
                Id = j.Id,
                Kind = j.Kind,
                Title = j.Title,
                SourcePath = j.SourcePath,
                TargetKind = j.TargetKind,
                ExtractionMethod = j.ExtractionMethod,
                Status = j.Status,
                ResultPath = j.ResultPath,
                Error = j.Error,
                CreatedUtc = j.CreatedUtc,
                StartedUtc = j.StartedUtc,
                CompletedUtc = j.CompletedUtc
            }).ToList();
        }

        try
        {
            _persistSummaries(summaries);
        }
        catch
        {
            // Never fail a job because settings persistence threw.
        }
    }

    public void Dispose()
    {
        CancelAll();
        _gate.Dispose();
    }
}
