using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Infrastructure.Radarr.Models;
using Ruvarr.Infrastructure.Sonarr.Models;
using Ruvarr.Programs.Commands.AddProgramToRadarr;
using Ruvarr.Programs.Commands.AddProgramToSonarr;
using Ruvarr.Programs.Commands.ClearManualSeasons;
using Ruvarr.Programs.Filters;
using Ruvarr.Programs.Commands.DownloadEpisode;
using Ruvarr.Programs.Commands.MatchEpisode;
using Ruvarr.Programs.Commands.MatchProgram;
using Ruvarr.Programs.Commands.MatchProgramEpisodes;
using Ruvarr.Programs.Commands.MatchProgramToTmdb;
using Ruvarr.Programs.Commands.RefreshProgram;
using Ruvarr.Programs.Commands.RemoveEpisodeMatch;
using Ruvarr.Programs.Commands.RemoveProgramMatch;
using Ruvarr.Programs.Commands.SetManualSeasons;
using Ruvarr.Programs.Events;
using Ruvarr.Programs.Queries.GetEpisodeMatchSuggestion;
using Ruvarr.Programs.Queries.GetMatchedTvdbEpisodeIds;
using Ruvarr.Programs.Queries.GetProgram;
using Ruvarr.Programs.Queries.GetProgramEpisodes;
using Ruvarr.Programs.Queries.GetPrograms;
using Ruvarr.Programs.Queries.GetRadarrQualityProfiles;
using Ruvarr.Programs.Queries.GetRadarrRootFolders;
using Ruvarr.Programs.Queries.GetSonarrQualityProfiles;
using Ruvarr.Programs.Queries.GetSonarrRootFolders;
using Ruvarr.Programs.Queries.GetTvdbSeriesEpisodes;
using Ruvarr.Programs.Queries.SearchTmdbMovies;
using Ruvarr.Programs.Queries.SearchTvdbSeries;

namespace Ruvarr.Programs;

internal static class ServiceCollectionExtensions
{
    internal static IServiceCollection AddPrograms(this IServiceCollection services)
    {
        services.AddTransient<IDomainEventHandler<ProgramCreatedEvent>, BroadcastEventHandler<ProgramCreatedEvent>>();
        services.AddTransient<IDomainEventHandler<ProgramMatchedTvdbEvent>, ProgramMatchedTvdbEventHandler>();
        services.AddTransient<IDomainEventHandler<ProgramMatchedTmdbEvent>, BroadcastEventHandler<ProgramMatchedTmdbEvent>>();
        services.AddTransient<IDomainEventHandler<ProgramUnmatchedEvent>, BroadcastEventHandler<ProgramUnmatchedEvent>>();
        services.AddTransient<IDomainEventHandler<ProgramRefreshRequestedEvent>, ProgramRefreshRequestedEventHandler>();
        services.AddTransient<IDomainEventHandler<EpisodeAddedToMatchedProgramEvent>, EpisodeAddedToMatchedProgramEventHandler>();
        services.AddTransient<IDomainEventHandler<EpisodeMatchedEvent>, BroadcastEventHandler<EpisodeMatchedEvent>>();
        services.AddTransient<IDomainEventHandler<EpisodeUnmatchedEvent>, BroadcastEventHandler<EpisodeUnmatchedEvent>>();
        services.AddTransient<IDomainEventHandler<ProgramMonitoredStatusChangedEvent>, BroadcastEventHandler<ProgramMonitoredStatusChangedEvent>>();
        services.AddTransient<IDomainEventHandler<ProgramMissingEpisodesChangedEvent>, BroadcastEventHandler<ProgramMissingEpisodesChangedEvent>>();
        services.AddTransient<IDomainEventHandler<MovieRadarrStatusChangedEvent>, BroadcastEventHandler<MovieRadarrStatusChangedEvent>>();
        services.AddTransient<IDomainEventHandler<EpisodeSonarrStatusChangedEvent>, BroadcastEventHandler<EpisodeSonarrStatusChangedEvent>>();
        services.AddTransient<IDomainEventHandler<EpisodeNumbersChangedEvent>, BroadcastEventHandler<EpisodeNumbersChangedEvent>>();
        services.AddTransient<IRequestHandler<GetProgramQuery, ProgramSummary?>, GetProgramHandler>();
        services.AddTransient<IStreamingRequestHandler<GetProgramsQuery, ProgramSummary>, GetProgramsHandler>();
        services.AddTransient<IRequestHandler<GetProgramEpisodesQuery, List<EpisodeSummary>>, GetProgramEpisodesHandler>();
        services.AddTransient<IRequestHandler<GetTvdbSeriesEpisodesQuery, IReadOnlyList<TvdbSeriesEpisode>>, GetTvdbSeriesEpisodesHandler>();
        services.AddTransient<IRequestHandler<SearchTvdbSeriesQuery, IReadOnlyList<TvdbSeriesSuggestion>>, SearchTvdbSeriesHandler>();
        services.AddTransient<IRequestHandler<GetEpisodeMatchSuggestionQuery, EpisodeMatchSuggestion?>, GetEpisodeMatchSuggestionHandler>();
        services.AddTransient<IRequestHandler<GetMatchedTvdbEpisodeIdsQuery, IReadOnlySet<int>>, GetMatchedTvdbEpisodeIdsHandler>();
        services.AddTransient<IRequestHandler<MatchEpisodeCommand>, MatchEpisodeHandler>();
        services.AddTransient<IRequestHandler<RemoveEpisodeMatchCommand>, RemoveEpisodeMatchHandler>();
        services.AddTransient<IRequestHandler<MatchProgramCommand>, MatchProgramHandler>();
        services.AddTransient<IRequestHandler<RemoveProgramMatchCommand>, RemoveProgramMatchHandler>();
        services.AddTransient<IRequestHandler<SearchTmdbMoviesQuery, IReadOnlyList<TmdbMovieSuggestion>>, SearchTmdbMoviesHandler>();
        services.AddTransient<IRequestHandler<MatchProgramToTmdbCommand>, MatchProgramToTmdbHandler>();
        services.AddTransient<IRequestHandler<DownloadEpisodeCommand>, DownloadEpisodeHandler>();
        services.AddTransient<IRequestHandler<MatchProgramEpisodesCommand>, MatchProgramEpisodesHandler>();
        services.AddTransient<IRequestHandler<RefreshProgramCommand>, RefreshProgramHandler>();
        services.AddTransient<IRequestHandler<SetManualSeasonsCommand>, SetManualSeasonsHandler>();
        services.AddTransient<IRequestHandler<ClearManualSeasonsCommand>, ClearManualSeasonsHandler>();
        services.AddTransient<IRequestHandler<AddProgramToSonarrCommand>, AddProgramToSonarrHandler>();
        services.AddTransient<IRequestHandler<GetSonarrRootFoldersQuery, Result<IReadOnlyList<RootFolder>>>, GetSonarrRootFoldersHandler>();
        services.AddTransient<IRequestHandler<GetSonarrQualityProfilesQuery, Result<IReadOnlyList<QualityProfile>>>, GetSonarrQualityProfilesHandler>();
        services.AddTransient<IRequestHandler<AddProgramToRadarrCommand>, AddProgramToRadarrHandler>();
        services.AddTransient<IRequestHandler<GetRadarrRootFoldersQuery, Result<IReadOnlyList<RadarrRootFolder>>>, GetRadarrRootFoldersHandler>();
        services.AddTransient<IRequestHandler<GetRadarrQualityProfilesQuery, Result<IReadOnlyList<RadarrQualityProfile>>>, GetRadarrQualityProfilesHandler>();
        services.AddScoped<ProgramsFilterState>();

        return services;
    }
}