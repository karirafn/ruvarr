using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Radarr;
using Ruvarr.Infrastructure.Radarr.Models;

namespace Ruvarr.Programs.Queries.GetRadarrQualityProfiles;

internal sealed class GetRadarrQualityProfilesHandler(IRadarrClient radarr)
    : IRequestHandler<GetRadarrQualityProfilesQuery, Result<IReadOnlyList<RadarrQualityProfile>>>
{
    public Task<Result<IReadOnlyList<RadarrQualityProfile>>> Handle(GetRadarrQualityProfilesQuery request, CancellationToken cancellationToken) =>
        radarr.GetQualityProfilesAsync(cancellationToken);
}
