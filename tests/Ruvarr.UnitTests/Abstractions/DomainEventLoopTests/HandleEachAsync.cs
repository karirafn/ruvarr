using System.Threading.Channels;

using Ruvarr.Abstractions;
using Ruvarr.Testing.Logging;

using Shouldly;

namespace Ruvarr.UnitTests.Abstractions.DomainEventLoopTests;

public sealed class HandleEachAsync : IDisposable
{
    private readonly Channel<TestEvent> _events = Channel.CreateUnbounded<TestEvent>();
    private readonly RecordingLogger<HandleEachAsync> _logger = new();
    private readonly CancellationTokenSource _cts = new();

    private sealed record TestEvent(int Number);

    [Fact]
    public async Task HandlesTheNextEvent_AfterHandlingOneThrows()
    {
        // Arrange
        List<int> handled = [];
        Task loop = Loop(e =>
        {
            if (e.Number == 1)
            {
                throw new InvalidOperationException("boom");
            }

            handled.Add(e.Number);
            return Task.CompletedTask;
        });

        // Act
        await PublishAsync(new TestEvent(1));
        await PublishAsync(new TestEvent(2));
        _events.Writer.Complete();
        await loop.WaitAsync(TestContext.Current.CancellationToken);

        // Assert
        handled.ShouldBe([2]);
    }

    [Fact]
    public async Task LogsOneWarningNamingTheEventType_WhenHandlingThrows()
    {
        // Arrange
        Task loop = Loop(_ => throw new InvalidOperationException("boom"));

        // Act
        await PublishAsync(new TestEvent(1));
        _events.Writer.Complete();
        await loop.WaitAsync(TestContext.Current.CancellationToken);

        // Assert
        _logger.Entries.ShouldBe([(LogLevel.Warning, "Failed to handle TestEvent")]);
    }

    [Fact]
    public async Task LogsNothing_AndEndsQuietly_WhenHandlingThrowsAfterTheTokenIsCancelled()
    {
        // Arrange
        Task loop = Loop(async _ =>
        {
            await _cts.CancelAsync();
            throw new ObjectDisposedException("scope");
        });

        // Act
        await PublishAsync(new TestEvent(1));
        await loop.WaitAsync(TestContext.Current.CancellationToken);

        // Assert
        loop.IsCompletedSuccessfully.ShouldBeTrue();
        _logger.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task EndsQuietly_WhenTheTokenIsCancelledWhileWaitingForAnEvent()
    {
        // Arrange
        Task loop = Loop(_ => Task.CompletedTask);

        // Act
        await _cts.CancelAsync();
        await loop.WaitAsync(TestContext.Current.CancellationToken);

        // Assert
        loop.IsCompletedSuccessfully.ShouldBeTrue();
        _logger.Entries.ShouldBeEmpty();
    }

    public void Dispose() => _cts.Dispose();

    private Task Loop(Func<TestEvent, Task> handle) =>
        _events.Reader.ReadAllAsync(CancellationToken.None).HandleEachAsync(handle, _logger, _cts.Token);

    private async Task PublishAsync(TestEvent @event) =>
        await _events.Writer.WriteAsync(@event, TestContext.Current.CancellationToken);
}
