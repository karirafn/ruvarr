using Microsoft.EntityFrameworkCore;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Infrastructure.Tmdb;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Programs.Domain;

using TMDbLib.Objects.Exceptions;
using TMDbLib.Objects.Movies;

namespace Ruvarr.Programs.Commands.MatchProgramToTmdb;

internal sealed class MatchProgramToTmdbHandler(
    RuvarrDbContext dbContext,
    ITmdbMovieClient tmdb,
    ProgramRefreshNotifier programRefreshNotifier,
    IDomainEventBroadcaster broadcaster) : IRequestHandler<MatchProgramToTmdbCommand>
{
    public async Task<RuvarrResult> Handle(MatchProgramToTmdbCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (command.TmdbId is < 1 or > 10_000_000)
        {
            return ProgramErrors.TmdbMovieIdOutOfRange;
        }

        RuvProgram? program = await dbContext.Set<RuvProgram>()
            .Include(x => x.Series)
            .Include(x => x.Movie)
            .Where(x => x.RuvId == command.RuvId)
            .FirstOrDefaultAsync(cancellationToken);

        if (program is null)
        {
            return ProgramErrors.ProgramNotFound;
        }

        Movie? details;
        try
        {
            details = await tmdb.GetMovieAsync(command.TmdbId, MovieMethods.Undefined, cancellationToken);
        }
        catch (NotFoundException)
        {
            return TmdbErrors.MovieNotFound;
        }
        catch (Exception ex) when (ex is TMDbException or HttpRequestException)
        {
            return TmdbErrors.Unreachable;
        }

        if (details is null)
        {
            return TmdbErrors.MovieNotFound;
        }

        if (details.ReleaseDate is not DateTime releaseDate)
        {
            return TmdbErrors.MovieWithoutReleaseDate;
        }

        TmdbMovie movie = await dbContext.Set<TmdbMovie>()
            .Where(x => x.TmdbId == command.TmdbId)
            .FirstOrDefaultAsync(cancellationToken)
            ?? TmdbMovie.Create(command.TmdbId, details.Title ?? details.OriginalTitle ?? string.Empty, releaseDate.Year);

        program.MatchTmdb(movie);

        await dbContext.SaveChangesAsync(cancellationToken);

        // The scheduled sync would pick the newly matched program up eventually; queueing it now syncs its RÚV episode at once.
        programRefreshNotifier.PriorityEnqueue(program.RuvId, program.Name);
        broadcaster.Publish(new QueueChangedEvent<ProgramRefreshQueueItemSummary>());

        return RuvarrResult.Success;
    }
}
