using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Radarr.Models;

namespace Ruvarr.Programs.Queries.GetRadarrRootFolders;

internal sealed class GetRadarrRootFoldersHandler(IRadarrClient radarr)
    : IRequestHandler<GetRadarrRootFoldersQuery, Result<IReadOnlyList<RadarrRootFolder>>>
{
    public Task<Result<IReadOnlyList<RadarrRootFolder>>> Handle(GetRadarrRootFoldersQuery request, CancellationToken cancellationToken) =>
        radarr.GetRootFoldersAsync(cancellationToken);
}
