using System.Globalization;
using System.Linq.Expressions;
using System.Text.RegularExpressions;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Tvdb.Models;
using Ruvarr.Programs.Events;
using Ruvarr.RomanNumerals;

namespace Ruvarr.Programs.Domain;

internal sealed partial class RuvProgram
{
    private const int MaxDescriptionLength = 4096;

    private readonly List<IDomainEvent> _domainEvents = [];
    private readonly List<RuvEpisode> _episodes = [];

    private RuvProgram()
    {
    }

    public IReadOnlyList<IDomainEvent> DomainEvents => _domainEvents;

    public void ClearDomainEvents() => _domainEvents.Clear();

    public required int RuvId { get; init; }

    public required string Channel { get; init; }

    public required string Name { get; init; }

    public required string? ForeignName { get; init; }

    /// <summary>RÚV burned English subtitles into the picture, and publishes a plain version, if any, as another program.</summary>
    public bool IsEnglishSubtitled => IsEnglishSubtitledName(Name);

    // RÚV writes both "Name (with English subtitles)" and "Name - with English subtitles". Its subtitle fields and
    // descriptions don't tell the versions apart: plain programs carry the same values.
    public static bool IsEnglishSubtitledName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        return name.Contains("with English subtitles", StringComparison.OrdinalIgnoreCase);
    }

    public bool HasMultipleEpisodes { get; private set; }

    public bool IsMovieCandidate { get; private set; }

    /// <summary>RÚV tags the program <c>kvikmyndir</c>; any other movie candidate is a documentary.</summary>
    public bool IsFilm { get; private set; }

    /// <summary>
    /// A program whose RÚV episodes the episode sync keeps: a series, a movie candidate, or a program already matched to TMDB.
    /// </summary>
    public static Expression<Func<RuvProgram, bool>> IsEpisodeSynced { get; } =
        x => x.HasMultipleEpisodes || x.IsMovieCandidate || x.Movie != null;

    public required DateTime Created { get; init; }

    public DateTime? Matched { get; private set; }

    public DateTime? NextLookup { get; private set; }

    public int LookupCount { get; private set; }

    public bool IsMonitored { get; private set; }

    public bool HasMissingEpisodes { get; private set; }

    /// <summary>Set by a manual refresh; the next TVDB episode lookup re-checks automatic links, then clears it.</summary>
    public bool MatchRecheckRequested { get; private set; }

    /// <summary>The user removed the program's match; lookups leave it unmatched until the user matches it.</summary>
    public bool IsLeftUnmatched { get; private set; }

    public string? Slug { get; private set; }

    public string? Description { get; private set; }

    public Uri? ImageUrl { get; private set; }

    public TvdbSeries? Series { get; private set; }

    public TmdbMovie? Movie { get; private set; }

    public IReadOnlyList<RuvEpisode> Episodes => _episodes.AsReadOnly();

    /// <summary>Set by the user; takes precedence over the season parsed from the name. Null when Automatic.</summary>
    public ManualSeasons? ManualSeasons { get; private set; }

    public ParsedSeason? ParsedSeason => ParseSeason(Name, ForeignName);

    public int SeasonNumber => ParsedSeason?.Number ?? 0;

    /// <summary>The manual seasons when set, otherwise the season parsed from the name; ascending, possibly empty.</summary>
    public IReadOnlyList<int> DeclaredSeasons =>
        ManualSeasons?.Numbers ?? (SeasonNumber > 0 ? [SeasonNumber] : []);

    /// <summary>M from "Þáttur N af M" when every generic title gives the same M; null when none does or they differ.</summary>
    public int? StatedSeasonLength => StatedSeasonLengthOf(_episodes.Select(x => x.Title));

    /// <summary>M from "Þáttur N af M" when every generic title among <paramref name="titles"/> gives the same M; null when none does or they differ.</summary>
    public static int? StatedSeasonLengthOf(IEnumerable<string> titles)
    {
        ArgumentNullException.ThrowIfNull(titles);

        List<int> lengths = [.. titles
            .Select(x => GenericEpisodeTitlePattern().Match(x))
            .Where(x => x.Success)
            .Select(x => int.Parse(x.Groups["of"].ValueSpan, CultureInfo.InvariantCulture))
            .Distinct()];

        return lengths.Count == 1 ? lengths[0] : null;
    }

    /// <summary>How many episodes RÚV says a season has: <see cref="StatedSeasonLength"/>, otherwise the number of published episodes.</summary>
    public int ExpectedSeasonLength => StatedSeasonLength ?? _episodes.Count;

    /// <summary>
    /// Whether an Automatic episode-number link should be unmatched: the program declares no season, the link's TVDB
    /// episode number equals the title's number N, and its TVDB season has fewer than the stated season length episodes.
    /// A link whose Icelandic TVDB title matches the RÚV title is kept, and so is one whose TVDB episode aired on the RÚV
    /// episode's first-run date: air-date matching would make it again.
    /// </summary>
    public bool RejectsEpisodeNumberLink(RuvEpisode episode, IReadOnlyList<Episode> tvdbEpisodes, IEnumerable<string> linkedIslTitles)
    {
        ArgumentNullException.ThrowIfNull(episode);
        ArgumentNullException.ThrowIfNull(tvdbEpisodes);
        ArgumentNullException.ThrowIfNull(linkedIslTitles);

        if (DeclaredSeasons.Count > 0
            || StatedSeasonLength is not int statedLength
            || episode.MatchOrigin != MatchOrigin.Automatic
            || episode.TvdbEpisodes.Count != 1
            || !episode.TryGetEpisodeNumber(out int number))
        {
            return false;
        }

        int linkedId = episode.TvdbEpisodes[0].TvdbId;
        Episode? linked = tvdbEpisodes.FirstOrDefault(x => x.Id == linkedId);

        if (linked is null || linked.SeasonNumber <= 0 || linked.Number != number || linked.AiredDate() == episode.FirstRunDate)
        {
            return false;
        }

        return tvdbEpisodes.Count(x => x.SeasonNumber == linked.SeasonNumber) < statedLength
            && !linkedIslTitles.Any(episode.IsMatch);
    }

    public static ParsedSeason? ParseSeason(string name, string? foreignName) =>
        ParseSeasonFromSuffix(name) ?? ParseSeasonFromSuffix(foreignName);

    private static ParsedSeason? ParseSeasonFromSuffix(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        string suffix = name.Split(' ')[^1];

        if (RomanNumeral.TryParse(suffix, out RomanNumeral? rn) && rn.Number > 0)
        {
            return new ParsedSeason(suffix, rn.Number);
        }

        if (int.TryParse(suffix, out int n) && n > 0)
        {
            return new ParsedSeason(suffix, n);
        }

        return null;
    }

    public static RuvProgram Create(int id, string channel, string name, string? foreignName, bool multipleEpisodes, bool movieCandidate = false, string? slug = null, Uri? imageUrl = null, string? description = null, bool film = false)
    {
        RuvProgram program = new()
        {
            RuvId = id,
            Channel = channel,
            Name = name,
            ForeignName = foreignName,
            HasMultipleEpisodes = multipleEpisodes,
            IsMovieCandidate = movieCandidate,
            IsFilm = film,
            Created = DateTime.UtcNow,
            Slug = SanitizeSlug(slug),
            ImageUrl = imageUrl,
            Description = TruncateDescription(description),
        };

        program._domainEvents.Add(new ProgramCreatedEvent(program));

        return program;
    }

    public void UpdateSlug(string? slug) => Slug = SanitizeSlug(slug);

    public void UpdateImageUrl(Uri? imageUrl) => ImageUrl = imageUrl;

    public void UpdateDescription(string? description) => Description = TruncateDescription(description);

    private static string? TruncateDescription(string? description) =>
        description?.Length > MaxDescriptionLength ? description[..MaxDescriptionLength] : description;

    private static string? SanitizeSlug(string? slug) =>
        slug is not null && SlugPattern().IsMatch(slug) ? slug : null;

    [GeneratedRegex(@"^[a-z0-9\-]{1,128}$")]
    private static partial Regex SlugPattern();

    public void UpdateHasMultipleEpisodes(bool value)
    {
        if (HasMultipleEpisodes == value)
        {
            return;
        }

        HasMultipleEpisodes = value;
    }

    public void UpdateIsMovieCandidate(bool value)
    {
        if (IsMovieCandidate == value)
        {
            return;
        }

        IsMovieCandidate = value;
    }

    public void UpdateIsFilm(bool value)
    {
        if (IsFilm == value)
        {
            return;
        }

        IsFilm = value;
    }

    public void SetMonitoredStatus(bool monitored)
    {
        if (IsMonitored == monitored)
        {
            return;
        }

        IsMonitored = monitored;
        _domainEvents.Add(new ProgramMonitoredStatusChangedEvent(RuvId, monitored));
    }

    public void SetHasMissingEpisodes(bool hasMissingEpisodes)
    {
        if (HasMissingEpisodes == hasMissingEpisodes)
        {
            return;
        }

        HasMissingEpisodes = hasMissingEpisodes;
        _domainEvents.Add(new ProgramMissingEpisodesChangedEvent(RuvId, hasMissingEpisodes));
    }

    public void MatchTvdb(TvdbSeries series)
    {
        ArgumentNullException.ThrowIfNull(series);

        // A season number only means something for its own series.
        if (Series is not null && Series.TvdbId != series.TvdbId)
        {
            ManualSeasons = null;
        }

        // A TVDB episode id belongs to one series, so links to another series' episodes are wrong, Manual ones too.
        if (Series?.TvdbId != series.TvdbId)
        {
            foreach (RuvEpisode episode in Episodes)
            {
                episode.Unmatch();
                episode.ClearLeftUnmatched();
            }
        }

        // A program is either a series or a movie; the TVDB and TMDB pipelines must never both claim it.
        Movie = null;
        LookupCount++;
        NextLookup = null;
        Matched = DateTime.UtcNow;
        Series = series;
        IsLeftUnmatched = false;
        _domainEvents.Add(new ProgramMatchedTvdbEvent(RuvId, Name));
    }

    public IReadOnlyList<AbsentTvdbLink> UpdateTvdbEpisodeNumbers(IReadOnlyCollection<Episode> tvdbEpisodes)
    {
        ArgumentNullException.ThrowIfNull(tvdbEpisodes);

        if (tvdbEpisodes.Count == 0)
        {
            return [];
        }

        // A repeated id would make ToDictionary throw; the last one wins.
        Dictionary<int, Episode> byId = [];
        foreach (Episode tvdbEpisode in tvdbEpisodes)
        {
            byId[tvdbEpisode.Id] = tvdbEpisode;
        }

        List<AbsentTvdbLink> absent = [];
        foreach (RuvEpisode episode in Episodes)
        {
            bool changed = false;
            foreach (TvdbEpisode link in episode.TvdbEpisodes)
            {
                if (byId.TryGetValue(link.TvdbId, out Episode? current))
                {
                    changed |= link.UpdateNumbers(current.SeasonNumber, current.Number);
                }
                else
                {
                    absent.Add(new AbsentTvdbLink(episode, link.TvdbId));
                }
            }

            if (changed)
            {
                _domainEvents.Add(new EpisodeNumbersChangedEvent(episode));
            }
        }

        return absent;
    }

    public RuvarrResult SetManualSeasons(IEnumerable<int> seasons, IEnumerable<int> seriesSeasonNumbers)
    {
        ArgumentNullException.ThrowIfNull(seasons);
        ArgumentNullException.ThrowIfNull(seriesSeasonNumbers);

        if (Series is null)
        {
            return ProgramErrors.ManualSeasonsRequireSeries;
        }

        Result<ManualSeasons> created = ManualSeasons.Create(seasons);
        if (created.IsFailure)
        {
            return created.Error;
        }

        ManualSeasons manualSeasons = created.FromResult();
        HashSet<int> regularSeasons = [.. seriesSeasonNumbers.Where(x => x > 0)];
        if (!manualSeasons.Numbers.All(regularSeasons.Contains))
        {
            return ProgramErrors.ManualSeasonNotInSeries;
        }

        ManualSeasons = manualSeasons;
        return RuvarrResult.Success;
    }

    public void ClearManualSeasons() => ManualSeasons = null;

    public void MatchTmdb(TmdbMovie movie)
    {
        ArgumentNullException.ThrowIfNull(movie);

        // A program is either a series or a movie; the TVDB and TMDB pipelines must never both claim it,
        // and manual seasons only mean something for a series.
        Series = null;
        ManualSeasons = null;
        LookupCount++;
        NextLookup = null;
        Matched = DateTime.UtcNow;
        Movie = movie;
        IsLeftUnmatched = false;
        _domainEvents.Add(new ProgramMatchedTmdbEvent(RuvId, Name));
    }

    public void LeaveUnmatched()
    {
        Series = null;
        Movie = null;
        ManualSeasons = null;
        Matched = null;
        LookupCount = 0;
        NextLookup = null;
        MatchRecheckRequested = false;
        SetMonitoredStatus(false);
        SetHasMissingEpisodes(false);

        // Each episode's links point into the removed series, and an episode's own flag would outlive the match it
        // was about.
        foreach (RuvEpisode episode in _episodes)
        {
            episode.Unmatch();
            episode.ClearLeftUnmatched();
        }

        IsLeftUnmatched = true;
        _domainEvents.Add(new ProgramUnmatchedEvent(RuvId, Name));
    }

    public void RequestRefresh(bool userRequested = false)
    {
        // Mirrors when ProgramRefreshRequestedEventHandler enqueues the TVDB episode lookup, the only clearer of the flag.
        if (Series is not null && HasMultipleEpisodes)
        {
            MatchRecheckRequested = true;
        }

        _domainEvents.Add(new ProgramRefreshRequestedEvent(RuvId, Name, Series is not null, HasMultipleEpisodes, userRequested, IsLeftUnmatched));
    }

    public void CompleteMatchRecheck() => MatchRecheckRequested = false;

    public void ScheduleLookup()
    {
        LookupCount++;
        NextLookup = LookupSchedule.ComputeNextLookup(LookupCount);
    }

    public void PostponeLookup() => NextLookup = DateTime.UtcNow.AddHours(1);

    /// <summary>
    /// Adds a new episode or, when an episode with the same RuvId already exists, updates its title,
    /// description, stream address, expiry date and subtitle address where they differ. A blank title never overwrites a stored title. A new episode with a blank title takes
    /// <see cref="Name"/> on a single-episode program and is rejected on a multi-episode one.
    /// Returns true only when a new episode is added.
    /// </summary>
    public bool TryAddEpisode(string id, Uri uri, string? title, string description, DateTime firstRun, TimeSpan duration, DateOnly? fileExpires = null, Uri? subtitlesUrl = null)
    {
        bool untitled = string.IsNullOrWhiteSpace(title);

        RuvEpisode? existing = _episodes.FirstOrDefault(x => x.RuvId == id);
        if (existing is not null)
        {
            if (!untitled && !existing.Title.Equals(title, StringComparison.Ordinal))
            {
                existing.UpdateTitle(title!);
            }

            if (!existing.Description.Equals(description, StringComparison.Ordinal))
            {
                existing.UpdateDescription(description);
            }

            if (existing.Uri != uri)
            {
                existing.UpdateUri(uri);
            }

            if (existing.ExpiryDate != RuvEpisode.NormalizeExpiryDate(fileExpires))
            {
                existing.UpdateExpiryDate(fileExpires);
            }

            if (existing.SubtitlesUri != subtitlesUrl)
            {
                existing.UpdateSubtitlesUri(subtitlesUrl);
            }

            return false;
        }

        // RÚV sends no episode title for single-episode programs such as movies.
        if (untitled && HasMultipleEpisodes)
        {
            return false;
        }

        string episodeTitle = untitled ? Name : title!;

        RuvEpisode episode = RuvEpisode.Create(this, id, uri, episodeTitle, description, firstRun, duration, fileExpires, subtitlesUrl);
        _episodes.Add(episode);

        if (Series is not null)
        {
            _domainEvents.Add(new EpisodeAddedToMatchedProgramEvent(RuvId, Name));
        }

        return true;
    }

    public void RemoveEpisode(RuvEpisode episode)
    {
        _episodes.Remove(episode);
    }

    /// <summary>The production year RÚV states in the description ("frá 1994"), 1800–2099; <c>null</c> when absent.</summary>
    public int? ProductionYear
    {
        get
        {
            if (Description is null)
            {
                return null;
            }

            Match match = ProductionYearPattern().Match(Description);
            return match.Success && int.Parse(match.Groups["year"].Value, CultureInfo.InvariantCulture) is >= 1800 and <= 2099 and int year
                ? year
                : null;
        }
    }

    [GeneratedRegex(@"\b(?:frá árinu|frá|from)\s+(?<year>\d{4})\b", RegexOptions.IgnoreCase)]
    private static partial Regex ProductionYearPattern();

    [GeneratedRegex(@"^[Þþ]áttur \d+ af (?<of>\d+)$")]
    private static partial Regex GenericEpisodeTitlePattern();

    /// <summary>
    /// The TVDB season Episode Number matching aligns the program with: the declared season when there is exactly
    /// one, none when there are several, otherwise the unique season whose episode count equals the
    /// expected season length. 0 when unresolved.
    /// </summary>
    public int ResolveMatchingSeason(IEnumerable<Episode> tvdbEpisodes)
    {
        ArgumentNullException.ThrowIfNull(tvdbEpisodes);

        IReadOnlyList<int> declaredSeasons = DeclaredSeasons;

        if (declaredSeasons.Count > 0)
        {
            // "Þáttur N" numbering across several seasons is unknown, so only a single declared season aligns.
            return declaredSeasons.Count == 1 ? declaredSeasons[0] : 0;
        }

        int expectedSeasonLength = ExpectedSeasonLength;
        List<int> matchingSeasons = [.. tvdbEpisodes
            .Where(x => x.SeasonNumber > 0)
            .GroupBy(x => x.SeasonNumber)
            .Where(g => g.Count() == expectedSeasonLength)
            .Select(g => g.Key)];

        return matchingSeasons.Count == 1 ? matchingSeasons[0] : 0;
    }

    public SeasonConstraint ResolveSeasonConstraint(IEnumerable<int> seriesSeasonNumbers) =>
        ManualSeasons is not null
            ? SeasonConstraint.StrictTo(ManualSeasons)
            : SeasonConstraint.Resolve(SeasonNumber, seriesSeasonNumbers);
}