using Ruvarr.Contracts;

namespace Ruvarr.Movies.Queries.GetMovies;

public sealed record GetMoviesQuery(bool? IsMatched, RadarrMovieStatus? RadarrStatus, bool? IsPendingLookup);
