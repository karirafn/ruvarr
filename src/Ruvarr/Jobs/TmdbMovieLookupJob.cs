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
/// Matches a movie candidate to TMDB without guessing. It searches RÚV's foreign name first, because that is not always a title (it can be a programming strand);
/// when that finds no match it searches the RÚV name and accepts only results with Icelandic evidence: original language <c>is</c> with an equal original title, or a single
/// result whose Icelandic translation is equal. Of the results whose title equals the search text (ignoring letter case, punctuation and extra spaces), exactly one
/// may have a runtime within ±10 % of the RÚV broadcast (see <see cref="RuvEpisode.IsWithinRuntimeWindow"/>), and it
/// must have a release date. When that finds no match and RÚV states a production year in the description, a fallback accepts the one result whose title equals
/// the foreign name or RÚV name (also ignoring accents and a leading article), whose release year equals that year and whose runtime is within ±15 % (or 1 minute).
/// Anything else waits for the next lookup or a manual match.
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
            .Where(x => !x.IsLeftUnmatched)
            .Where(x => x.Episodes.Any())
            .Where(x => x.NextLookup == null || x.NextLookup <= DateTime.UtcNow)
            .OrderBy(x => x.NextLookup)
            .FirstOrDefaultAsync(cancellationToken);

        if (program is null)
        {
            logger.LogDebug("No RÚV program pending TMDB lookup");
            return;
        }

        RuvEpisode episode = program.Episodes.MaxBy(x => x.FirstRun)!;

        string? foreignName = program.ForeignName?.Trim();
        bool searchForeignFirst = !string.IsNullOrEmpty(foreignName)
            && !string.Equals(foreignName, program.Name.Trim(), StringComparison.Ordinal);

        SearchOutcome outcome;
        try
        {
            outcome = searchForeignFirst
                ? await SearchAsync(foreignName!, episode, requireIcelandicEvidence: false, cancellationToken)
                : await SearchAsync(program.Name, episode, requireIcelandicEvidence: false, cancellationToken);

            if (searchForeignFirst && outcome is NoMatch)
            {
                outcome = await SearchAsync(program.Name, episode, requireIcelandicEvidence: true, cancellationToken);
            }

            if (outcome is NoMatch && program.ProductionYear is int productionYear)
            {
                outcome = await SearchWithProductionYearAsync(program, episode, foreignName, productionYear, cancellationToken);
            }
        }
#pragma warning disable S2139 // The rethrow is required so JobExecutionListener records the failure for the dashboard.
        catch (Exception ex) when (
            // An invalid key fails every program alike, so it is left alone and retried as soon as the key is corrected.
            (ex is APIException and not TMDbAuthenticationException)
            || ex is GeneralHttpException
            || ex is HttpRequestException
            // TMDbLib's own HttpClient reports a timeout as a cancellation while the job token is still live.
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            program.PostponeLookup();
            await dbContext.SaveChangesAsync(cancellationToken);
            logger.LogWarning(
                ex,
                "TMDB lookup for '{Program}' failed; postponed to {Timestamp}",
                program.Name,
                program.NextLookup?.ToString("yyyy-MM-dd - HH:mm", CultureInfo.InvariantCulture));
            throw;
        }
#pragma warning restore S2139

        if (outcome is not Matched { Movie: { ReleaseDate: DateTime releaseDate } match })
        {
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

    private closed record class SearchOutcome;

    private sealed record Failed : SearchOutcome;

    private sealed record NoMatch : SearchOutcome;

    private sealed record Matched(Movie Movie) : SearchOutcome;

    private async Task<SearchOutcome> SearchAsync(
        string searchText, RuvEpisode episode, bool requireIcelandicEvidence, CancellationToken cancellationToken)
    {
        logger.LogDebug("Searching TMDB for '{Name}'", searchText);
        SearchContainer<SearchMovie>? result = await tmdb.SearchMovieAsync(searchText, cancellationToken);

        if (result?.Results is null)
        {
            return new Failed();
        }

        List<int> sameTitleIds = await FindSameTitleIdsAsync(result.Results, searchText, requireIcelandicEvidence, cancellationToken);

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
                return new Failed();
            }

            if (details is not null && episode.IsWithinRuntimeWindow(details.Runtime))
            {
                inWindow.Add(details);
            }
        }

        if (inWindow is not [{ ReleaseDate: not null } match])
        {
            logger.LogDebug(
                "{Count} same-title TMDB result(s) for '{Name}' are within the runtime window of {Minutes} min",
                inWindow.Count, searchText, episode.Duration.TotalMinutes);
            return new NoMatch();
        }

        return new Matched(match);
    }

    private async Task<SearchOutcome> SearchWithProductionYearAsync(
        RuvProgram program, RuvEpisode episode, string? foreignName, int productionYear, CancellationToken cancellationToken)
    {
        string[] names = [.. new[] { foreignName, program.Name.Trim() }.Where(x => !string.IsNullOrEmpty(x)).Select(x => x!)];
        string[] queries = [.. names.Concat(names.Select(x => x.WithoutLeadingArticle()))
            .Where(x => x.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)];

        Dictionary<int, SearchMovie> pooled = [];
        foreach (string query in queries)
        {
            logger.LogDebug("Searching TMDB for '{Name}' with production year {Year}", query, productionYear);
            SearchContainer<SearchMovie>? result = await tmdb.SearchMovieAsync(query, cancellationToken);

            if (result?.Results is null)
            {
                return new Failed();
            }

            foreach (SearchMovie found in result.Results.Where(x => x.MediaType == MediaType.Movie))
            {
                pooled.TryAdd(found.Id, found);
            }
        }

        List<Movie> qualified = [];
        foreach (int id in pooled.Keys)
        {
            Movie? details;
            try
            {
                details = await tmdb.GetMovieAsync(id, MovieMethods.Translations, cancellationToken);
            }
            catch (Exception ex) when (ex is APIException or HttpRequestException)
            {
                logger.LogWarning(ex, "TMDB details for movie {TmdbId} failed; rescheduling the lookup for '{Name}'", id, program.Name);
                return new Failed();
            }

            if (details?.ReleaseDate?.Year == productionYear
                && episode.IsWithinFallbackRuntimeWindow(details.Runtime)
                && HasTitleEqualToAny(details, names))
            {
                qualified.Add(details);
            }
        }

        if (qualified is not [var match])
        {
            logger.LogDebug("{Count} TMDB result(s) for '{Name}' qualify for production year {Year}", qualified.Count, program.Name, productionYear);
            return new NoMatch();
        }

        return new Matched(match);
    }

    private static bool HasTitleEqualToAny(Movie movie, string[] names)
    {
        string? icelandicName = movie.Translations?.Translations?.FirstOrDefault(x => x.Iso_639_1 == "is")?.Data?.Name;
        string?[] titles = [movie.Title, movie.OriginalTitle, icelandicName];

        return titles.Any(t => !string.IsNullOrWhiteSpace(t) && names.Any(n => t.EqualsFolded(n)));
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

    private async Task<List<int>> FindSameTitleIdsAsync(List<SearchMovie> results, string searchText, bool requireIcelandicEvidence, CancellationToken cancellationToken)
    {
        List<int> ids = [.. results
            .Where(x => x.MediaType == MediaType.Movie)
            .Where(x => requireIcelandicEvidence
                ? x.OriginalLanguage == "is" && x.OriginalTitle is not null && x.OriginalTitle.EqualsSanitized(searchText)
                : (x.Title is not null && x.Title.EqualsSanitized(searchText))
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