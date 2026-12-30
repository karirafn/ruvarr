using Microsoft.EntityFrameworkCore;

using Quartz;

using Ruvarr.Abstractions;
using Ruvarr.Activity;
using Ruvarr.Dashboard;
using Ruvarr.Downloads;
using Ruvarr.LibraryCheck;
using Ruvarr.Downloads.MisplacedFiles;
using Ruvarr.Health;
using Ruvarr.Infrastructure.FFmpeg;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Movies;
using Ruvarr.Programs;
using Ruvarr.Infrastructure.Ruv;
using Ruvarr.Infrastructure.Sonarr;
using Ruvarr.Infrastructure.Tmdb;
using Ruvarr.Infrastructure.Tvdb;
using Ruvarr.Jobs;
using Ruvarr.Jobs.Monitoring;
using Ruvarr.ProgramRefreshQueue;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.RadarrFolderCheck;
using Ruvarr.RadarrFolderCheck.Jobs;
using Ruvarr.RadarrWebhook;
using Ruvarr.RadarrWebhook.Jobs;
using Ruvarr.Settings;
using Ruvarr.SonarrFolderCheck;
using Ruvarr.SonarrFolderCheck.Jobs;
using Ruvarr.SonarrWebhook;
using Ruvarr.SonarrWebhook.Jobs;
using Ruvarr.TvdbEpisodeLookup;
using Ruvarr.TvdbEpisodeLookup.Jobs;
using Ruvarr.TvdbEpisodeLookup.Notifiers;
using Ruvarr.TvdbEpisodeLookup.Strategies;
using Ruvarr.TvdbSeriesLookup.Jobs;
using Ruvarr.TvdbSeriesLookup.Notifiers;

namespace Ruvarr;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddRuvarr(this IServiceCollection services, string dbConnectionString, string settingsFilePath)
    {
        services.AddSettings(settingsFilePath);
        services.AddSingleton<TimeProvider>(TimeProvider.System);
        services.AddSingleton<IDomainEventBroadcaster, DomainEventBroadcaster>();
        services.AddSingleton<JobOutcomeNotifier>();
        services.AddSingleton<ProgramRefreshNotifier>();
        services.AddSingleton<ProgramRefreshFailures>();
        services.AddSingleton<TvdbSeriesLookupNotifier>();
        services.AddSingleton<TvdbEpisodeLookupNotifier>();
        services.AddMemoryCache(options => options.SizeLimit = 512);
        services.AddFfmpeg();
        services.AddTmdb();
        services.AddTvdb();
        services.AddSonarr();
        services.AddRadarr();
        services.AddRuv();
        // Episode matching strategies — ORDER MATTERS: translation first, then episode number, then part-one sibling, then air date
        services.AddScoped<IEpisodeMatchingStrategy, TranslationMatchingStrategy>();
        services.AddScoped<IEpisodeMatchingStrategy, EpisodeNumberMatchingStrategy>();
        services.AddScoped<IEpisodeMatchingStrategy, PartOneSiblingMatchingStrategy>();
        services.AddScoped<IEpisodeMatchingStrategy, AirDateMatchingStrategy>();
        services.AddScoped<ITvdbEpisodeMatcher, TvdbEpisodeMatcher>();

        services.AddDashboard();
        services.AddPrograms();
        services.AddMovies();
        services.AddDownloads();
        services.AddActivity();
        services.AddLibraryCheck();
        services.AddSonarrWebhook();
        services.AddRadarrWebhook();
        services.AddSonarrFolderCheck();
        services.AddRadarrFolderCheck();
        services.AddHealth();

        services.AddQuartz(options =>
        {
            JobKey ruvSeriesSync = new(nameof(RuvProgramRefreshJob));
            options.AddJob<RuvProgramRefreshJob>(x => x.WithIdentity(ruvSeriesSync))
                .AddTrigger(trigger => trigger
                    .ForJob(ruvSeriesSync)
                    .StartNow()
                    .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromHours(RefreshSchedule.ProgramRefreshIntervalHours))
                    .RepeatForever()));

            JobKey ruvEpisodeSync = new(nameof(RuvEpisodesSyncJob));
            options.AddJob<RuvEpisodesSyncJob>(x => x.WithIdentity(ruvEpisodeSync))
                .AddTrigger(trigger => trigger
                    .ForJob(ruvEpisodeSync)
                    .StartNow()
                    .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromSeconds(5))
                    .RepeatForever()));

            JobKey tmdbMovieLookup = new(nameof(TmdbMovieLookupJob));
            options.AddJob<TmdbMovieLookupJob>(x => x.WithIdentity(tmdbMovieLookup))
                .AddTrigger(trigger => trigger
                    .ForJob(tmdbMovieLookup)
                    .StartNow()
                    .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromSeconds(5))
                    .RepeatForever()));

            JobKey tvdbSeriesLookup = new(nameof(TvdbSeriesLookupJob));
            options.AddJob<TvdbSeriesLookupJob>(x => x.WithIdentity(tvdbSeriesLookup))
                .AddTrigger(trigger => trigger
                    .ForJob(tvdbSeriesLookup)
                    .StartNow()
                    .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromSeconds(5))
                    .RepeatForever()));

            JobKey tvdbEpisodeLookup = new(nameof(TvdbEpisodeLookupJob));
            options.AddJob<TvdbEpisodeLookupJob>(x => x.WithIdentity(tvdbEpisodeLookup))
                .AddTrigger(trigger => trigger
                    .ForJob(tvdbEpisodeLookup)
                    .StartNow()
                    .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromSeconds(5))
                    .RepeatForever()));

            JobKey tvdbEpisodeLookupRetry = new(nameof(TvdbEpisodeLookupRetryJob));
            options.AddJob<TvdbEpisodeLookupRetryJob>(x => x.WithIdentity(tvdbEpisodeLookupRetry))
                .AddTrigger(trigger => trigger
                    .ForJob(tvdbEpisodeLookupRetry)
                    .StartNow()
                    .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromMinutes(10))
                    .RepeatForever()));

            JobKey tvdbEpisodeNumberCheck = new(nameof(TvdbEpisodeNumberCheckJob));
            options.AddJob<TvdbEpisodeNumberCheckJob>(x => x.WithIdentity(tvdbEpisodeNumberCheck))
                .AddTrigger(trigger => trigger
                    .ForJob(tvdbEpisodeNumberCheck)
                    .StartNow()
                    .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromHours(24))
                    .RepeatForever()));

            JobKey downloadQueue = new(nameof(DownloadQueueProcessor));
            options.AddJob<DownloadQueueProcessor>(x => x.WithIdentity(downloadQueue))
                .AddTrigger(trigger => trigger
                    .ForJob(downloadQueue)
                    .StartNow()
                    .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromSeconds(5))
                    .RepeatForever()));

            JobKey downloadRetry = new(nameof(DownloadRetryJob));
            options.AddJob<DownloadRetryJob>(x => x.WithIdentity(downloadRetry))
                .AddTrigger(trigger => trigger
                    .ForJob(downloadRetry)
                    .StartNow()
                    .WithSimpleSchedule(x => x.WithInterval(TimeSpan.FromMinutes(10))
                    .RepeatForever()));

            JobKey misplacedFileRepair = new(nameof(MisplacedFileRepairJob));
            options.AddJob<MisplacedFileRepairJob>(x => x.WithIdentity(misplacedFileRepair))
                .AddTrigger(trigger => trigger
                    .ForJob(misplacedFileRepair)
                    .StartNow()
                    .WithSimpleSchedule(x => x.WithInterval(MisplacedFileRepairJob.Interval)
                    .RepeatForever()));

            // No StartNow: the startup reconcile is triggered once the host listens (SonarrWebhookStartupReconcile).
            options.AddJob<SonarrWebhookReconcileJob>(x => x.WithIdentity(SonarrWebhookReconcileJob.Key))
                .AddTrigger(trigger => trigger
                    .ForJob(SonarrWebhookReconcileJob.Key)
                    .StartAt(DateTimeOffset.UtcNow.Add(SonarrWebhookReconcileJob.Interval))
                    .WithSimpleSchedule(x => x.WithInterval(SonarrWebhookReconcileJob.Interval)
                    .RepeatForever()));

            // No StartNow: the startup reconcile is triggered once the host listens (RadarrWebhookStartupReconcile).
            options.AddJob<RadarrWebhookReconcileJob>(x => x.WithIdentity(RadarrWebhookReconcileJob.Key))
                .AddTrigger(trigger => trigger
                    .ForJob(RadarrWebhookReconcileJob.Key)
                    .StartAt(DateTimeOffset.UtcNow.Add(RadarrWebhookReconcileJob.Interval))
                    .WithSimpleSchedule(x => x.WithInterval(RadarrWebhookReconcileJob.Interval)
                    .RepeatForever()));

            // StartNow runs the check at startup; the save handler triggers it on demand.
            options.AddJob<SonarrFolderCheckJob>(x => x.WithIdentity(SonarrFolderCheckJob.Key))
                .AddTrigger(trigger => trigger
                    .ForJob(SonarrFolderCheckJob.Key)
                    .StartNow()
                    .WithSimpleSchedule(x => x.WithInterval(SonarrFolderCheckJob.Interval)
                    .RepeatForever()));

            // StartNow runs the check at startup; the save handler triggers it on demand.
            options.AddJob<RadarrFolderCheckJob>(x => x.WithIdentity(RadarrFolderCheckJob.Key))
                .AddTrigger(trigger => trigger
                    .ForJob(RadarrFolderCheckJob.Key)
                    .StartNow()
                    .WithSimpleSchedule(x => x.WithInterval(RadarrFolderCheckJob.Interval)
                    .RepeatForever()));

            JobKey tvdbIslTranslationBackfill = new(nameof(TvdbIslTranslationBackfillJob));
            options.AddJob<TvdbIslTranslationBackfillJob>(x => x.WithIdentity(tvdbIslTranslationBackfill))
                .AddTrigger(trigger => trigger
                    .ForJob(tvdbIslTranslationBackfill)
                    .StartNow());

            options.AddJobListener<JobExecutionListener>();
        });
        services.AddQuartzHostedService(x => x.WaitForJobsToComplete = true);

        services.AddDbContext<RuvarrDbContext>(options =>
        {
            options.UseSqlite(dbConnectionString);
            options.UseSnakeCaseNamingConvention();
        });

        return services;
    }

    private static void AddTmdb(this IServiceCollection services)
    {
        services.AddSingleton<TmdbClientProvider>();
        services.AddSingleton<ITmdbMovieClient, TmdbMovieClient>();
    }
}