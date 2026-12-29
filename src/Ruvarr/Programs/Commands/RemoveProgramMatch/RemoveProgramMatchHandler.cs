using Microsoft.EntityFrameworkCore;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Programs.Domain;

namespace Ruvarr.Programs.Commands.RemoveProgramMatch;

internal sealed class RemoveProgramMatchHandler(
    ILogger<RemoveProgramMatchHandler> logger,
    RuvarrDbContext dbContext) : IRequestHandler<RemoveProgramMatchCommand>
{
    public async Task<RuvarrResult> Handle(RemoveProgramMatchCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        RuvProgram? program = await dbContext.Set<RuvProgram>()
            .Include(x => x.Series)
            .Include(x => x.Movie)
            .Include(x => x.Episodes)
            .ThenInclude(x => x.TvdbEpisodes)
            .Include(x => x.Episodes)
            .ThenInclude(x => x.DownloadQueueItems)
            .Where(x => x.RuvId == command.RuvId)
            .FirstOrDefaultAsync(cancellationToken);

        if (program is null)
        {
            logger.LogWarning("RÚV program with Ruv ID {RuvId} not found", command.RuvId);
            return ProgramErrors.ProgramNotFound;
        }

        List<DownloadQueueItem> items = [.. program.Episodes.SelectMany(x => x.DownloadQueueItems)];

        // The download would import into a match the user just removed; Ruvarr cannot stop it, so the user waits.
        if (items.Any(x => x.Status is DownloadQueueStatus.Downloading))
        {
            return ProgramErrors.DownloadRunning;
        }

        // Dismissed while the program still holds its match, so each event carries the item's movie or episode kind.
        List<DownloadQueueItem> waiting = [.. items
            .Where(x => x.Status is DownloadQueueStatus.Pending or DownloadQueueStatus.Failed or DownloadQueueStatus.Exhausted)];
        foreach (DownloadQueueItem item in waiting)
        {
            item.DismissForRemovedMatch();
            dbContext.Set<DownloadQueueItem>().Remove(item);
        }

        program.LeaveUnmatched();
        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Removed the match of RÚV program {Name} ({RuvId}) and deleted {Count} waiting or failed download(s)",
            program.Name,
            program.RuvId,
            waiting.Count);

        return RuvarrResult.Success;
    }
}
