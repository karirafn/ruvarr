namespace Ruvarr.Programs.Domain;

internal sealed class TmdbMovie
{
    private readonly List<RuvProgram> _programs = [];

    private TmdbMovie()
    {
    }

    public required int TmdbId { get; init; }

    public required string Name { get; init; }

    public required int Year { get; init; }

    public IReadOnlyList<RuvProgram> Programs => _programs.AsReadOnly();

    // The oldest surviving motion picture dates from 1874; an earlier year is a data error.
    private const int MinYear = 1874;
    private const int MaxYear = 9999;

    public static TmdbMovie Create(int id, string name, int year)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(id, 1);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfLessThan(year, MinYear);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(year, MaxYear);

        return new()
        {
            TmdbId = id,
            Name = name,
            Year = year
        };
    }
}