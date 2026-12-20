using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Movies.Filters;
using Ruvarr.Movies.Queries.GetMovies;

namespace Ruvarr.Movies;

internal static class ServiceCollectionExtensions
{
    public static IServiceCollection AddMovies(this IServiceCollection services)
    {
        services.AddTransient<IRequestHandler<GetMoviesQuery, IReadOnlyList<MovieSummary>>, GetMoviesHandler>();
        services.AddScoped<MoviesFilterState>();

        return services;
    }
}
