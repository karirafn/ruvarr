using Ruvarr.Abstractions;
using Ruvarr.Dashboard.Queries.GetNeedsAttention;
using Ruvarr.Dashboard.Queries.GetPipelineHealth;
using Ruvarr.Dashboard.Queries.GetShowsFeed;

namespace Ruvarr.Dashboard;

internal static class ServiceCollectionExtensions
{
    internal static IServiceCollection AddDashboard(this IServiceCollection services)
    {
        services.AddTransient<IRequestHandler<GetNeedsAttentionQuery, NeedsAttentionList>, GetNeedsAttentionHandler>();
        services.AddTransient<IRequestHandler<GetShowsFeedQuery, ShowsFeed>, GetShowsFeedHandler>();
        services.AddTransient<IRequestHandler<GetPipelineHealthQuery, PipelineHealth>, GetPipelineHealthHandler>();

        return services;
    }
}
