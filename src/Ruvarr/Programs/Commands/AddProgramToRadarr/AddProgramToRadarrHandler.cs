using Microsoft.EntityFrameworkCore;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Radarr.Models;
using Ruvarr.Programs.Domain;

namespace Ruvarr.Programs.Commands.AddProgramToRadarr;

internal sealed class AddProgramToRadarrHandler(
    RuvarrDbContext dbContext,
    IRadarrClient radarr,
    IRadarrMissingMoviesCache missingMoviesCache,
    ILogger<AddProgramToRadarrHandler> logger) : IRequestHandler<AddProgramToRadarrCommand>
{
    public async Task<RuvarrResult> Handle(AddProgramToRadarrCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        RuvProgram? program = await dbContext.Set<RuvProgram>()
            .Include(x => x.Movie)
            .Where(x => x.RuvId == command.RuvId)
            .FirstOrDefaultAsync(cancellationToken);

        if (program is null)
        {
            return ProgramErrors.ProgramNotFound;
        }

        if (program.Movie is not TmdbMovie movie)
        {
            return ProgramErrors.ProgramNotMatched;
        }

        Result<IReadOnlyList<RadarrRootFolder>> rootFolders = await radarr.GetRootFoldersAsync(cancellationToken);
        if (rootFolders.IsFailure)
        {
            return RadarrErrors.Unreachable;
        }

        if (!rootFolders.FromResult().Any(f => f.Path == command.RootFolderPath))
        {
            return RadarrErrors.InvalidRootFolderPath;
        }

        Result<IReadOnlyList<RadarrQualityProfile>> qualityProfiles = await radarr.GetQualityProfilesAsync(cancellationToken);
        if (qualityProfiles.IsFailure)
        {
            return RadarrErrors.Unreachable;
        }

        if (!qualityProfiles.FromResult().Any(p => p.Id == command.QualityProfileId))
        {
            return RadarrErrors.InvalidQualityProfileId;
        }

        RuvarrResult added = await radarr.AddMovieAsync(
            new RadarrAddMovieRequest(movie.TmdbId, movie.Name, command.QualityProfileId, command.RootFolderPath),
            cancellationToken);

        if (added.IsFailure)
        {
            return RadarrErrors.AddMovieFailed;
        }

        await RefreshRadarrStatusAsync(movie, cancellationToken);

        return RuvarrResult.Success;
    }

    // Refreshing at once lets a movie that is now Missing queue its download without waiting for the next sync.
    private async Task RefreshRadarrStatusAsync(TmdbMovie movie, CancellationToken cancellationToken)
    {
        // The cached missing list predates the add, so without this the new movie would read as not tracked.
        missingMoviesCache.InvalidateMissingMovies();

        Result<RadarrMovieStatus> status = await radarr.GetMovieStatusAsync(movie.TmdbId, cancellationToken);

        if (status.IsFailure)
        {
            // The add itself succeeded; the next sync reads the status again.
            logger.LogWarning(
                "Radarr movie status lookup failed for '{Movie}' after adding it ({ErrorCode}); keeping the stored Radarr status",
                movie.Name,
                status.Error.Code);
            return;
        }

        movie.UpdateRadarrStatus(status.FromResult());
        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
