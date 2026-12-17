using Bunit;

using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.UnitTests.Activity;

namespace Ruvarr.UnitTests.Dashboard.Components;

// Sections get a real broadcaster and clock; only their query handlers are substituted.
public abstract class DashboardSectionTestBase : BunitContext
{
    private readonly ActivityHarness _activity = new();
    private readonly DomainEventBroadcaster _events = new();

    protected DashboardSectionTestBase()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton<IDomainEventBroadcaster>(_events);
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton(_activity.Monitor);
    }

    protected static TimeSpan Wait { get; } = TimeSpan.FromSeconds(10);

    protected void Publish<TEvent>(TEvent @event) where TEvent : class => _events.Publish(@event);

    protected IRequestHandler<TQuery, TResult> Returns<TQuery, TResult>(TResult result)
    {
        IRequestHandler<TQuery, TResult> handler = Substitute.For<IRequestHandler<TQuery, TResult>>();
        handler.Handle(Arg.Any<TQuery>(), Arg.Any<CancellationToken>()).Returns(result);
        Services.AddSingleton(handler);
        return handler;
    }

    protected void NeverReturns<TQuery, TResult>()
    {
        IRequestHandler<TQuery, TResult> handler = Substitute.For<IRequestHandler<TQuery, TResult>>();
        handler.Handle(Arg.Any<TQuery>(), Arg.Any<CancellationToken>()).Returns(new TaskCompletionSource<TResult>().Task);
        Services.AddSingleton(handler);
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        await base.DisposeAsyncCore();
        await _activity.DisposeAsync();
    }
}
