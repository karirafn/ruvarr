using Microsoft.AspNetCore.Components;

using Ruvarr.Abstractions;

namespace Ruvarr.Dashboard.Components;

// Each dashboard section owns one query and re-runs it only on the events that change its answer,
// so a busy part of the pipeline never reloads the quiet ones.
public abstract class DashboardSection<TQuery, TResult> : ComponentBase, IAsyncDisposable
    where TQuery : new()
    where TResult : class
{
    internal const int DebounceDelayMs = 500;

    private readonly CancellationTokenSource _cts = new();
    private CancellationTokenSource? _debounce;
    private ITimer? _refreshTimer;

    [Inject]
    private IServiceScopeFactory ScopeFactory { get; set; } = default!;

    [Inject]
    private IDomainEventBroadcaster Broadcaster { get; set; } = default!;

    [Inject]
    private TimeProvider Time { get; set; } = default!;

    protected TResult? Data { get; private set; }

    protected CancellationToken Disposing => _cts.Token;

    // State with no event of its own (job outcomes, the stall clock) is re-read on this interval.
    protected virtual TimeSpan? RefreshInterval => null;

    protected abstract void WatchChanges();

    protected void Watch<TEvent>() where TEvent : class =>
        _ = WatchAsync(Broadcaster.Subscribe<TEvent>(_cts.Token), _cts.Token);

    protected virtual Task OnLoadedAsync(TResult data) => Task.CompletedTask;

    protected override void OnInitialized()
    {
        WatchChanges();
        if (RefreshInterval is { } interval)
        {
            _refreshTimer = Time.CreateTimer(state => _ = ReloadAsync(), null, interval, interval);
        }

        _ = ReloadAsync();
    }

    protected async Task ReloadAsync()
    {
        try
        {
            await using AsyncServiceScope scope = ScopeFactory.CreateAsyncScope();
            IRequestHandler<TQuery, TResult> handler = scope.ServiceProvider.GetRequiredService<IRequestHandler<TQuery, TResult>>();
            TResult data = await handler.Handle(new TQuery(), _cts.Token);
            await InvokeAsync(async () =>
            {
                Data = data;
                await OnLoadedAsync(data);
                StateHasChanged();
            });
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
            // Component disposed mid-load
        }
        catch (ObjectDisposedException) when (_cts.IsCancellationRequested)
        {
            // Scope torn down with the circuit
        }
    }

    protected async Task<RuvarrResult> SendAsync<TCommand>(TCommand command)
    {
        await using AsyncServiceScope scope = ScopeFactory.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IRequestHandler<TCommand>>().Handle(command, _cts.Token);
    }

    private async Task WatchAsync<TEvent>(IAsyncEnumerable<TEvent> events, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (TEvent _ in events.WithCancellation(cancellationToken))
            {
                await DebouncedReloadAsync();
            }
        }
        catch (OperationCanceledException)
        {
            // Component disposed
        }
    }

    private async Task DebouncedReloadAsync()
    {
        if (_debounce is not null)
        {
            await _debounce.CancelAsync();
            _debounce.Dispose();
        }

        _debounce = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(DebounceDelayMs), Time, _debounce.Token);
            await ReloadAsync();
        }
        catch (OperationCanceledException)
        {
            // Debounce reset or component disposed
        }
    }

    public async ValueTask DisposeAsync()
    {
        await DisposeAsyncCore();
        GC.SuppressFinalize(this);
    }

    protected virtual async ValueTask DisposeAsyncCore()
    {
        if (_refreshTimer is not null)
        {
            await _refreshTimer.DisposeAsync();
        }

        await _cts.CancelAsync();
        _debounce?.Dispose();
        _cts.Dispose();
    }
}
