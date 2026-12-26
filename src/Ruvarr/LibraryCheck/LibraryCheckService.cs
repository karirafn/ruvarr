using Ruvarr.Abstractions;

namespace Ruvarr.LibraryCheck;

/// <summary>
/// Runs one library check at a time in the background, so it keeps going when the page is left, and holds its
/// results until the next check or a restart. Every change is published for <c>ActivityMonitor</c> (ADR 0017).
/// </summary>
internal sealed class LibraryCheckService(
    IServiceScopeFactory scopeFactory,
    IDomainEventBroadcaster broadcaster,
    ILogger<LibraryCheckService> logger) : IHostedService, IDisposable
{
    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _stopping = new();
    private CancellationTokenSource? _run;
    private Task _task = Task.CompletedTask;
    private LibraryCheckState _state = LibraryCheckState.NotRun;

    public LibraryCheckState Current
    {
        get
        {
            lock (_lock)
            {
                return _state;
            }
        }
    }

    /// <summary>Starts a check, or returns false while one is running.</summary>
    public bool TryStart()
    {
        CancellationTokenSource run;
        lock (_lock)
        {
            if (_state is LibraryCheckState.Running || _stopping.IsCancellationRequested)
            {
                return false;
            }

            _run?.Dispose();
            run = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
            _run = run;
            string runId = $"library-check-{Guid.NewGuid():N}";
            Publish(new LibraryCheckState.Running(runId, 0, 0, []));
            _task = Task.Run(() => RunAsync(runId, run.Token), CancellationToken.None);
        }

        return true;
    }

    public void Stop()
    {
        lock (_lock)
        {
            if (_state is LibraryCheckState.Running)
            {
                _run?.Cancel();
            }
        }
    }

    /// <summary>Queues the confirmed rows of the current results and removes those it queued.</summary>
    public async Task<LibraryReplaceOutcome> ReplaceAsync(IReadOnlyCollection<string> episodeRuvIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(episodeRuvIds);

        LibraryCheckState state = Current;
        if (state is LibraryCheckState.Running)
        {
            return new LibraryReplaceOutcome.Queued([], episodeRuvIds.Count);
        }

        List<LibraryCheckRow> confirmed = [.. state.Rows.Where(r => episodeRuvIds.Contains(r.EpisodeRuvId))];

        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        LibraryReplaceOutcome outcome = await scope.ServiceProvider.GetRequiredService<LibraryReplacer>()
            .ReplaceAsync(confirmed, cancellationToken);

        if (outcome is LibraryReplaceOutcome.Queued { Rows: { Count: > 0 } queued })
        {
            lock (_lock)
            {
                if (_state.RunId == state.RunId)
                {
                    HashSet<string> gone = [.. queued.Select(r => r.EpisodeRuvId)];
                    Publish(Without(_state, gone));
                }
            }
        }

        return outcome;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _stopping.CancelAsync();
        await _task.WaitAsync(cancellationToken);
    }

    public void Dispose()
    {
        _stopping.Dispose();
        _run?.Dispose();
    }

    private async Task RunAsync(string runId, CancellationToken cancellationToken)
    {
        List<LibraryCheckRow> rows = [];
        int checkedCount = 0;
        int total = 0;
        try
        {
            await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
            LibraryChecker checker = scope.ServiceProvider.GetRequiredService<LibraryChecker>();

            Result<IReadOnlyList<LibraryFile>> files = await checker.ListFilesAsync(cancellationToken);
            if (files.IsFailure)
            {
                logger.LogWarning("Library check stopped: Sonarr could not be read ({ErrorCode})", files.Error.Code);
                Finish(new LibraryCheckState.Failed(runId, "Sonarr could not be reached"));
                return;
            }

            total = files.FromResult().Count;
            Update(new LibraryCheckState.Running(runId, 0, total, []));

            foreach (LibraryFile file in files.FromResult())
            {
                if (await checker.CheckAsync(file, cancellationToken) is { } row)
                {
                    rows.Add(row);
                }

                checkedCount++;
                Update(new LibraryCheckState.Running(runId, checkedCount, total, [.. rows]));
            }

            logger.LogInformation("Library check found {Count} of {Total} episodes to replace", rows.Count, total);
            Finish(new LibraryCheckState.Finished(runId, total, rows));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Finish(new LibraryCheckState.Stopped(runId, checkedCount, total, rows));
        }
#pragma warning disable CA1031 // A failed check must end its run, or no new check could start.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            logger.LogError(ex, "Library check failed");
            Finish(new LibraryCheckState.Failed(runId, "Something went wrong; see the log"));
        }
    }

    private void Update(LibraryCheckState.Running state)
    {
        lock (_lock)
        {
            Publish(state);
        }
    }

    private void Finish(LibraryCheckState state)
    {
        lock (_lock)
        {
            Publish(state);
        }
    }

    private void Publish(LibraryCheckState state)
    {
        _state = state;
        broadcaster.Publish(new LibraryCheckChangedEvent(state));
    }

    private static LibraryCheckState Without(LibraryCheckState state, HashSet<string> episodeRuvIds)
    {
        List<LibraryCheckRow> rows = [.. state.Rows.Where(r => !episodeRuvIds.Contains(r.EpisodeRuvId))];
        return state switch
        {
            LibraryCheckState.Stopped stopped => stopped with { Rows = rows },
            LibraryCheckState.Finished finished => finished with { Rows = rows },
            _ => state,
        };
    }
}
