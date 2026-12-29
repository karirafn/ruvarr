using Microsoft.EntityFrameworkCore;

using Quartz;

using Ruvarr.Programs.Domain;
using Ruvarr.TvdbEpisodeLookup.Notifiers;

namespace Ruvarr.Jobs;

[DisallowConcurrentExecution]
internal sealed class TvdbEpisodeLookupRetryJob(
    ILogger<TvdbEpisodeLookupRetryJob> logger,
    RuvarrDbContext dbContext,
    TvdbEpisodeLookupNotifier notifier) : IJob
{
    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
    {
        logger.LogDebug("Starting TVDB episode lookup retry job");

        DateTime utcNow = DateTime.UtcNow;

        List<RuvProgram> programs = await dbContext.Set<RuvProgram>()
            .Where(x => x.Series != null)
            .Where(x => x.Episodes.Any(e => e.TvdbEpisodes.Count == 0 && !e.IsLeftUnmatched && (e.NextLookup == null || e.NextLookup <= utcNow)))
            .ToListAsync(cancellationToken);

        foreach (RuvProgram program in programs)
        {
            logger.LogInformation("Enqueuing TVDB episode lookup retry for program '{Name}'", program.Name);
            notifier.Enqueue(program.RuvId, program.Name);
        }
    }
}
