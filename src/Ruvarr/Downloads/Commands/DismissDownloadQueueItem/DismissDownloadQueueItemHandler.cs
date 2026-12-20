using Microsoft.EntityFrameworkCore;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;

namespace Ruvarr.Downloads.Commands.DismissDownloadQueueItem;

internal sealed class DismissDownloadQueueItemHandler(RuvarrDbContext dbContext)
    : IRequestHandler<DismissDownloadQueueItemCommand>
{
    public async Task<RuvarrResult> Handle(DismissDownloadQueueItemCommand command, CancellationToken cancellationToken)
    {
        // The program decides the item's kind, so the dismissed-file cleanup deletes from the right directory.
        DownloadQueueItem? item = await dbContext.Set<DownloadQueueItem>()
            .Include(x => x.Episode)
                .ThenInclude(x => x.Program)
            .Where(x => x.Episode.RuvId == command.EpisodeRuvId)
            .Where(x => x.Status != DownloadQueueStatus.Complete)
            .SingleOrDefaultAsync(cancellationToken);

        if (item is null)
        {
            return DownloadErrors.ItemNotFound;
        }

        if (!item.CanDismiss)
        {
            return DownloadErrors.ItemNotDismissable;
        }

        item.Dismiss();
        dbContext.Set<DownloadQueueItem>().Remove(item);
        await dbContext.SaveChangesAsync(cancellationToken);

        return RuvarrResult.Success;
    }
}
