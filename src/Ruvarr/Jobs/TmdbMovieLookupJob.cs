using System.Globalization;

using Microsoft.EntityFrameworkCore;

using Quartz;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Extensions;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Tmdb;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;

using TMDbLib.Objects.Exceptions;
using TMDbLib.Objects.General;
using TMDbLib.Objects.Movies;
using TMDbLib.Objects.Search;

namespace Ruvarr.Jobs;

/// <summary>
/// Matches a movie candidate to TMDB without guessing: of the results whose title equals the search text (ignoring letter case, punctuation and extra spaces), exactly one
/// may have a runtime within ±10 % of the RÚV broadcast (see <see cref="RuvEpisode.IsWithinRuntimeWindow"/>), and it
/// must have a release date. Anything else waits for the next lookup or a manual match.
/// </summary>
[DisallowConcurrentExecution]
internal sealed class TmdbMovieLookupJob(
    ILogger<TmdbMovieLookupJob> logger,
    RuvarrDbContext dbContext,
    ITmdbMovieClient tmdb,
    ISettingsStore settingsStore,
    IRadarrClient radarr) : IJob
{
    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        if (!settingsStore.Current.IsTmdbConfigured)
        {
            logger.LogDebug("Skipping {JobName}: TMDB is not configured", nameof(TmdbMovieLookupJob));
            return;
        }

        logger.LogDebug("Starting TMDB movie lookup job");

        // The runtime rule needs the RÚV episode, so a candidate waits, without backoff, until the episode sync has run.
        RuvProgram? program = await dbContext.Set<RuvProgram>()
            .Include(x => x.Episodes)
            .Where(x => x.IsMovieCandidate)
            .Where(x => x.Movie == null)
            .Where(x => x.Series == null)
            .Where(x => x.Episodes.Any())
            .Where(x => x.NextLookup == null || x.NextLookup <= DateTime.UtcNow)
            .OrderBy(x => x.NextLookup)
            .FirstOrDefaultAsync(cancellationToken);

        if (program is null)
        {
            logger.LogDebug("No RÚV program pending TMDB lookup");
            return;
        }

        string searchText = string.IsNullOrWhiteSpace(program.ForeignName)
            ? program.Name
            : program.ForeignName;

        RuvEpisode episode = program.Episodes.MaxBy(x => x.FirstRun)!;

        logger.LogDebug("Searching TMDB for '{Name}'", searchText);
        SearchContainer<SearchMovie>? result = await tmdb.SearchMovieAsync(searchText, cancellationToken);

        if (result?.Results is null)
        {
            await ScheduleLookupAsync(program, cancellationToken);
            return;
        }

        List<int> sameTitleIds = await FindSameTitleIdsAsync(result.Results, searchText, cancellationToken);

        List<Movie> inWindow = [];
        foreach (int id in sameTitleIds)
        {
            Movie? details;
            try
            {
                details = await tmdb.GetMovieAsync(id, MovieMethods.Undefined, cancellationToken);
            }
            catch (Exception ex) when (ex is APIException or HttpRequestException)
            {
                // Dropping the failed result could leave a single survivor and match it by elimination, which is a guess.
                logger.LogWarning(ex, "TMDB details for movie {TmdbId} failed; rescheduling the lookup for '{Name}'", id, searchText);
                await ScheduleLookupAsync(program, cancellationToken);
                return;
            }

            if (details is not null && episode.IsWithinRuntimeWindow(details.Runtime))
            {
                inWindow.Add(details);
            }
        }

        if (inWindow is not [{ ReleaseDate: DateTime releaseDate } match])
        {
            logger.LogDebug(
                "{Count} same-title TMDB result(s) for '{Name}' are within the runtime window of {Minutes} min",
                inWindow.Count, searchText, episode.Duration.TotalMinutes);
            await ScheduleLookupAsync(program, cancellationToken);
            return;
        }

        TmdbMovie entity = await dbContext.Set<TmdbMovie>()
            .Where(x => x.TmdbId == match.Id)
            .FirstOrDefaultAsync(cancellationToken)
            ?? TmdbMovie.Create(match.Id, match.Title ?? match.OriginalTitle ?? string.Empty, releaseDate.Year);

        program.MatchTmdb(entity);
        await RefreshRadarrStatusAsync(entity, cancellationToken);

        int added = await dbContext.SaveChangesAsync(cancellationToken);

        if (added > 0)
        {
            logger.LogInformation("Matched RÚV program '{Program}' with movie '{Movie}' ({Year})", program.Name, entity.Name, entity.Year);
        }
    }

    private async Task RefreshRadarrStatusAsync(TmdbMovie movie, CancellationToken cancellationToken)
    {
        if (!settingsStore.Current.IsRadarrConfigured)
        {
            return;
        }

        Result<RadarrMovieLookup> status = await radarr.GetMovieStatusAsync(movie.TmdbId, cancellationToken);

        if (status.IsFailure)
        {
            logger.LogWarning(
                "Radarr movie status lookup failed for '{Movie}' ({ErrorCode}); keeping the stored Radarr status",
                movie.Name,
                status.Error.Code);
            return;
        }

        movie.UpdateRadarrStatus(status.FromResult());
    }

    private async Task<List<int>> FindSameTitleIdsAsync(List<SearchMovie> results, string searchText, CancellationToken cancellationToken)
    {
        List<int> ids = [.. results
            .Where(x => x.MediaType == MediaType.Movie)
            .Where(x => (x.Title is not null && x.Title.EqualsSanitized(searchText))
                || (x.OriginalTitle is not null && x.OriginalTitle.EqualsSanitized(searchText)))
            .Select(x => x.Id)];

        if (ids is not [] || results.Count != 1)
        {
            return ids;
        }

        logger.LogDebug("TMDB returned single match but title and original title did not match '{Name}'. Checking translations", searchText);
        Movie? movie = await tmdb.GetMovieAsync(results[0].Id, MovieMethods.Translations, cancellationToken);

        string? icelandicName = movie?.Translations?
            .Translations?
            .FirstOrDefault(x => x.Iso_639_1 == "is")
            ?.Data
            ?.Name;

        if (!string.IsNullOrWhiteSpace(icelandicName) && icelandicName.EqualsSanitized(searchText))
        {
            logger.LogDebug("Matched TMDB icelandic translation '{Name}'", searchText);
            ids.Add(results[0].Id);
        }

        return ids;
    }

    private async Task ScheduleLookupAsync(RuvProgram program, CancellationToken cancellationToken)
    {
        program.ScheduleLookup();
        logger.LogDebug(
            "TMDB returned no match. Next lookup scheduled on {Timestamp}",
            program.NextLookup?.ToString("yyyy-MM-dd - hh:mm", CultureInfo.InvariantCulture));

        await dbContext.SaveChangesAsync(cancellationToken);
    }
}