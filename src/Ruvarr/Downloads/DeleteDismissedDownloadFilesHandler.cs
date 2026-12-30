using Microsoft.EntityFrameworkCore;

using Ruvarr.Abstractions;
using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.Events;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;

namespace Ruvarr.Downloads;

internal sealed class DeleteDismissedDownloadFilesHandler(
    RuvarrDbContext dbContext,
    DownloadFileStore fileStore,
    ISettingsStore settingsStore)
    : IDomainEventHandler<DownloadDismissedEvent>
{
    public async Task Handle(DownloadDismissedEvent @event, CancellationToken cancellationToken)
    {
        if (@event.Item.FileName is not { } fileName)
        {
            return;
        }

        if (@event.Item.Episode.Program.IsEnglishSubtitled
            && await IsRecordedByPlainEpisodeAsync(@event.Kind, fileName, cancellationToken))
        {
            return;
        }

        RuvarrSettings settings = settingsStore.Current;
        fileStore.DeleteCompleted(settings, @event.Kind, fileName);
        fileStore.DeleteIncomplete(settings, fileName);
    }

    // The dismissed row is already deleted, so only other items are found. Both versions of a program can get the same
    // file name, and then the file may be the plain one.
    private async Task<bool> IsRecordedByPlainEpisodeAsync(DownloadKind kind, string fileName, CancellationToken cancellationToken)
    {
        List<string> programNames = await dbContext.Set<DownloadQueueItem>()
            .ThatRecorded(kind, fileName)
            .Select(x => x.Episode.Program.Name)
            .ToListAsync(cancellationToken);

        return programNames.Any(x => !RuvProgram.IsEnglishSubtitledName(x));
    }
}
