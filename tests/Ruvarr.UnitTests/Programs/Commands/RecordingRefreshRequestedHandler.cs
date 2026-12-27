using NSubstitute;

using Ruvarr.Abstractions;
using Ruvarr.Programs.Events;

namespace Ruvarr.UnitTests.Programs.Commands;

// Captures the refresh requests RuvarrDbContext dispatches after a save.
internal sealed class RecordingRefreshRequestedHandler : IDomainEventHandler<ProgramRefreshRequestedEvent>
{
    public List<ProgramRefreshRequestedEvent> Events { get; } = [];

    public void RegisterWith(IServiceProvider serviceProvider) =>
        serviceProvider.GetService(typeof(IEnumerable<IDomainEventHandler<ProgramRefreshRequestedEvent>>))
            .Returns(new IDomainEventHandler<ProgramRefreshRequestedEvent>[] { this });

    public Task Handle(ProgramRefreshRequestedEvent @event, CancellationToken cancellationToken)
    {
        Events.Add(@event);
        return Task.CompletedTask;
    }
}
