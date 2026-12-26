using Ruvarr.Movies.Filters;

namespace Ruvarr.Movies.Queries.GetMovies;

public sealed record GetMoviesQuery(bool? IsMatched, LibraryStatusFilter Status, bool? IsPendingLookup, bool? IsFilm, bool? HasForeignName = null);
