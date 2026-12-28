using Ruvarr.Abstractions;
using Ruvarr.Downloads.Commands.DismissDownloadQueueItem;
using Ruvarr.Downloads.Commands.RetryDownloadQueueItem;
using Ruvarr.Downloads.Events;
using Ruvarr.Downloads.Notifiers;
using Ruvarr.Downloads.Queries.GetDownloadQueue;
using Ruvarr.Programs.Events;

namespace Ruvarr.Downloads;

internal static class ServiceCollectionExtensions
{
    internal static IServiceCollection AddDownloads(this IServiceCollection services)
    {
        services.AddHostedService<IncompleteDownloadCleanupService>();
        services.AddSingleton<DownloadFileStore>();
        services.AddTransient<SonarrImporter>();
        services.AddTransient<RadarrImporter>();
        services.AddSingleton(sp => new DownloadProgressNotifier(
            sp.GetRequiredService<IDomainEventBroadcaster>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System));
        services.AddTransient<IRequestHandler<DismissDownloadQueueItemCommand>, DismissDownloadQueueItemHandler>();
        services.AddTransient<IRequestHandler<RetryDownloadQueueItemCommand>, RetryDownloadQueueItemHandler>();
        services.AddTransient<IRequestHandler<GetDownloadQueueQuery, IReadOnlyList<DownloadQueueItemSummary>>, GetDownloadQueueHandler>();
        services.AddTransient<IDomainEventHandler<EpisodeMissingEvent>, EpisodeMissingEventHandler>();
        services.AddTransient<IDomainEventHandler<MovieMissingEvent>, MovieMissingEventHandler>();
        services.AddTransient<IDomainEventHandler<EpisodeDownloadRequestedEvent>, EpisodeDownloadRequestedEventHandler>();
        services.AddTransient<IDomainEventHandler<DownloadQueuedEvent>, BroadcastEventHandler<DownloadQueuedEvent>>();
        services.AddTransient<IDomainEventHandler<DownloadStartedEvent>, BroadcastEventHandler<DownloadStartedEvent>>();
        services.AddTransient<IDomainEventHandler<DownloadCompletedEvent>, BroadcastEventHandler<DownloadCompletedEvent>>();
        services.AddTransient<IDomainEventHandler<DownloadFailedEvent>, BroadcastEventHandler<DownloadFailedEvent>>();
        services.AddTransient<IDomainEventHandler<DownloadDiscardedEvent>, BroadcastEventHandler<DownloadDiscardedEvent>>();
        services.AddTransient<IDomainEventHandler<DownloadProgressUpdatedEvent>, BroadcastEventHandler<DownloadProgressUpdatedEvent>>();
        services.AddTransient<IDomainEventHandler<DownloadRetryScheduledEvent>, BroadcastEventHandler<DownloadRetryScheduledEvent>>();
        services.AddTransient<IDomainEventHandler<DownloadDismissedEvent>, BroadcastEventHandler<DownloadDismissedEvent>>();
        services.AddTransient<IDomainEventHandler<DownloadDismissedEvent>, DeleteDismissedDownloadFilesHandler>();

        return services;
    }
}