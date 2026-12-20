using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

using Ruvarr.Abstractions;
using Ruvarr.Downloads.Domain;
using Ruvarr.Programs.Domain;

namespace Ruvarr;

public sealed class RuvarrDbContext(DbContextOptions<RuvarrDbContext> options, IServiceProvider serviceProvider)
    : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.ApplyConfigurationsFromAssembly(typeof(RuvarrDbContext).Assembly);
    }

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        List<IDomainEvent> events = [
            .. ChangeTracker.Entries<RuvEpisode>().SelectMany(e => e.Entity.DomainEvents),
            .. ChangeTracker.Entries<RuvProgram>().SelectMany(e => e.Entity.DomainEvents),
            .. ChangeTracker.Entries<DownloadQueueItem>().SelectMany(e => e.Entity.DomainEvents),
            .. ChangeTracker.Entries<TmdbMovie>().SelectMany(e => e.Entity.DomainEvents),
        ];

        foreach (EntityEntry<RuvEpisode> entry in ChangeTracker.Entries<RuvEpisode>().ToList())
        {
            entry.Entity.ClearDomainEvents();
        }

        foreach (EntityEntry<RuvProgram> entry in ChangeTracker.Entries<RuvProgram>().ToList())
        {
            entry.Entity.ClearDomainEvents();
        }

        foreach (EntityEntry<DownloadQueueItem> entry in ChangeTracker.Entries<DownloadQueueItem>().ToList())
        {
            entry.Entity.ClearDomainEvents();
        }

        foreach (EntityEntry<TmdbMovie> entry in ChangeTracker.Entries<TmdbMovie>().ToList())
        {
            entry.Entity.ClearDomainEvents();
        }

        int result = await base.SaveChangesAsync(cancellationToken);

        foreach (IDomainEvent @event in events)
        {
            Type handlerType = typeof(IDomainEventHandler<>).MakeGenericType(@event.GetType());
            foreach (IDomainEventHandler handler in serviceProvider.GetServices(handlerType).OfType<IDomainEventHandler>())
            {
                await handler.Handle(@event, cancellationToken);
            }
        }

        if (ChangeTracker.HasChanges())
        {
            result += await base.SaveChangesAsync(cancellationToken);
        }

        return result;
    }
}