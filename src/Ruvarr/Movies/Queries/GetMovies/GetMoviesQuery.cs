using Ruvarr.Contracts;

namespace Ruvarr.Movies.Queries.GetMovies;

public sealed record GetMoviesQuery(bool? IsMatched, LibraryStatusFilter Status, bool? IsPendingLookup, bool? IsFilm, bool? HasForeignName = null);
