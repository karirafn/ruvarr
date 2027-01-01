using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Downloads.Domain;
using Ruvarr.Extensions;
using Ruvarr.Infrastructure.Ruv;
using Ruvarr.Programs.Events;

namespace Ruvarr.Programs.Domain;

internal sealed partial class RuvEpisode
{
    private readonly List<IDomainEvent> _domainEvents = [];
    private readonly List<TvdbEpisode> _tvdbEpisodes = [];

    private RuvEpisode()
    {
    }

    // 255 bytes (NAME_MAX on Linux) minus 15 for ".trim-subtitles", which FfmpegService.Trim's TrimFiles puts before
    // ".mp4". The ".tmp" sibling (4 bytes) and ".trim-out" (9 bytes) are shorter.
    private const int MaxFilenameBytes = 240;

    public IReadOnlyList<IDomainEvent> DomainEvents => _domainEvents;

    public void ClearDomainEvents() => _domainEvents.Clear();

    public required RuvProgram Program { get; init; }

    public required string RuvId { get; init; }

    public Uri Uri { get; private set; } = null!;

    public string Title { get; private set; } = string.Empty;

    public string Description { get; private set; } = string.Empty;

    public required DateTime FirstRun { get; init; }

    public DateOnly FirstRunDate => DateOnly.FromDateTime(FirstRun);

    public required DateTime Created { get; init; }

    public IReadOnlyList<TvdbEpisode> TvdbEpisodes => _tvdbEpisodes.AsReadOnly();

    public int LookupCount { get; private set; }

    public DateTime? Matched { get; private set; }

    /// <summary>How the current links were made; <c>null</c> while unmatched.</summary>
    public MatchOrigin? MatchOrigin { get; private set; }

    public DateTime? NextLookup { get; private set; }

    /// <summary>The user removed the episode's match; lookups leave it unmatched until the user matches it.</summary>
    public bool IsLeftUnmatched { get; private set; }

    public TimeSpan Duration { get; private set; }

    /// <summary>The first day RÚV no longer serves the episode; <c>null</c> when RÚV gives no date.</summary>
    public DateOnly? ExpiryDate { get; private set; }

    /// <summary>RÚV's subtitle file for the episode; <c>null</c> when RÚV publishes none.</summary>
    public Uri? SubtitlesUri { get; private set; }

    /// <summary>Whether a movie runtime in minutes is within the <see cref="RuntimeWindow"/> of this episode's duration.</summary>
    public bool IsWithinRuntimeWindow(int? runtimeMinutes) => RuntimeWindow.Contains(Duration, runtimeMinutes);

    /// <summary>Whether a movie runtime in minutes is within the wider <see cref="RuntimeWindow.ContainsFallback"/> window of this episode's duration.</summary>
    public bool IsWithinFallbackRuntimeWindow(int? runtimeMinutes) => RuntimeWindow.ContainsFallback(Duration, runtimeMinutes);

    private readonly List<DownloadQueueItem> _downloadQueueItems = [];
    public IReadOnlyList<DownloadQueueItem> DownloadQueueItems => _downloadQueueItems.AsReadOnly();

    /// <summary>
    /// Whether this is a plain version of <paramref name="other"/>, an episode with burned-in English subtitles:
    /// matched to the same TMDB movie, or linked to every TVDB episode <paramref name="other"/> is linked to.
    /// </summary>
    public bool IsPlainVersionOf(RuvEpisode other)
    {
        ArgumentNullException.ThrowIfNull(other);

        if (Program.IsEnglishSubtitled || !other.Program.IsEnglishSubtitled)
        {
            return false;
        }

        if (other.Program.Movie is { } movie)
        {
            return Program.Movie?.TmdbId == movie.TmdbId;
        }

        return other._tvdbEpisodes.Count > 0
            && other._tvdbEpisodes.All(link => _tvdbEpisodes.Any(own => own.TvdbId == link.TvdbId));
    }

    public Uri? RuvUrl =>
        string.IsNullOrEmpty(Program.Slug)
            ? null
            : new Uri($"https://www.ruv.is/sjonvarp/spila/{Uri.EscapeDataString(Program.Slug)}/{Program.RuvId}/{RuvId}");

    public string? SeasonEpisodeLabel => SeasonEpisodeLabelOf(_tvdbEpisodes);

    // "S01E02", or "S01E02E03" for a RÚV episode that covers several TVDB episodes; null while unmatched.
    internal static string? SeasonEpisodeLabelOf(IReadOnlyCollection<TvdbEpisode> tvdbEpisodes)
    {
        if (tvdbEpisodes.Count == 0)
        {
            return null;
        }

        List<TvdbEpisode> ordered = [.. tvdbEpisodes
            .OrderBy(e => e.SeasonNumber)
            .ThenBy(e => e.EpisodeNumber)];

        StringBuilder builder = new();
        builder.AppendFormat(CultureInfo.InvariantCulture, "S{0:D2}", ordered[0].SeasonNumber);
        foreach (TvdbEpisode episode in ordered)
        {
            builder.AppendFormat(CultureInfo.InvariantCulture, "E{0:D2}", episode.EpisodeNumber);
        }

        return builder.ToString();
    }

    public static RuvEpisode Create(RuvProgram program, string id, Uri uri, string title, string description, DateTime firstRun, TimeSpan duration, DateOnly? expiryDate = null, Uri? subtitlesUri = null)
    {
        return new RuvEpisode()
        {
            Program = program,
            RuvId = id,
            Uri = uri,
            Title = title,
            Description = description,
            FirstRun = firstRun,
            Duration = duration,
            ExpiryDate = NormalizeExpiryDate(expiryDate),
            SubtitlesUri = subtitlesUri,
            Created = DateTime.UtcNow,
        };
    }

    // RÚV sends a date in year 9999 for an episode it has no plan to remove.
    public static DateOnly? NormalizeExpiryDate(DateOnly? expiryDate) =>
        expiryDate is { Year: 9999 } ? null : expiryDate;

    public override string ToString()
    {
        string? label = SeasonEpisodeLabel;
        if (label is not null)
        {
            return $"{Program.Name} {label} - {Title}";
        }

        return RepeatsProgramName(Title) ? Program.Name : $"{Program.Name} - {Title}";
    }

    public string DownloadName
    {
        get
        {
            if (Program.Movie is { } movie)
            {
                return $"{movie.Name} ({movie.Year})";
            }

            string episodePart = SeasonEpisodeLabel ?? Title;
            return RepeatsProgramName(episodePart) ? Program.Name : $"{Program.Name} {episodePart}";
        }
    }

    private bool RepeatsProgramName(string episodePart) =>
        string.IsNullOrWhiteSpace(episodePart)
        || string.Equals(episodePart.Trim(), Program.Name.Trim(), StringComparison.OrdinalIgnoreCase);

    // Sonarr and Radarr read the quality from the resolution, source and codec tags; without them they guess a TV
    // source from the .mp4 extension. The source is WEB-DL and the codec H.264 rather than x264 because FFmpeg copies
    // the RÚV stream without re-encoding it. The tags follow Sanitized(), which would strip their dots and hyphens.
    public string ToFilename(StreamFormat format)
    {
        ArgumentNullException.ThrowIfNull(format);

        (string name, string suffix, string shortenedSuffix) = Program.Movie is { } movie
            ? (movie.Name, $" {movie.Year}", $".{movie.Year}")
            : EpisodeFilenameParts();

        string tail = $"{QualityTags(format)}-RUV.mp4";
        string full = $"{$"{name}{suffix}".Sanitized().Replace(' ', '.')}{tail}";
        if (Encoding.UTF8.GetByteCount(full) <= MaxFilenameBytes)
        {
            return full;
        }

        int budget = MaxFilenameBytes - Encoding.UTF8.GetByteCount(shortenedSuffix + tail);
        string cut = CutToBytes(name.Sanitized().Replace(' ', '.'), budget).TrimEnd('.', ' ');
        return cut.Length == 0 ? full : $"{cut}{shortenedSuffix}{tail}";
    }

    private static string CutToBytes(string value, int maxBytes)
    {
        int bytes = 0;
        int length = 0;
        foreach (Rune rune in value.EnumerateRunes())
        {
            bytes += rune.Utf8SequenceLength;
            if (bytes > maxBytes)
            {
                break;
            }

            length += rune.Utf16SequenceLength;
        }

        return value[..length];
    }

    // The name part is cut when too long; the shortened suffix always stays whole. An unmatched episode gets its RuvId
    // only when cut, to tell apart two episodes whose titles share their first characters.
    private (string Name, string Suffix, string ShortenedSuffix) EpisodeFilenameParts()
    {
        string namePart = string.IsNullOrWhiteSpace(Program.Series?.Name) ? Program.Name : Program.Series.Name;
        string? label = SeasonEpisodeLabel;
        if (label is not null)
        {
            return (namePart, $" {label}", $".{label}");
        }

        string name = RepeatsName(Title, namePart) ? namePart : $"{namePart} {Title}";
        return (name, string.Empty, $".{RuvId}");
    }

    private static string QualityTags(StreamFormat format)
    {
        string resolution = format.ResolutionTag is { } r ? $".{r}" : string.Empty;
        string codec = format.CodecTag is { } c ? $".{c}" : string.Empty;
        return $"{resolution}.WEB-DL{codec}";
    }

    private static bool RepeatsName(string episodePart, string namePart) =>
        string.IsNullOrWhiteSpace(episodePart)
        || string.Equals(episodePart.Trim(), namePart.Trim(), StringComparison.OrdinalIgnoreCase);

    public SonarrEpisodeStatus? SonarrStatus => CombineSonarrStatus([.. _tvdbEpisodes.Select(e => e.SonarrStatus)]);

    /// <summary>
    /// The Sonarr episode status of a RÚV episode from the statuses of its TVDB links: Downloaded only when
    /// every link is, otherwise Missing when any link is, otherwise NotTracked; <c>null</c> when unmatched.
    /// </summary>
    public static SonarrEpisodeStatus? CombineSonarrStatus(IReadOnlyCollection<SonarrEpisodeStatus> linkStatuses)
    {
        ArgumentNullException.ThrowIfNull(linkStatuses);

        if (linkStatuses.Count == 0)
        {
            return null;
        }

        if (linkStatuses.All(s => s == SonarrEpisodeStatus.Downloaded))
        {
            return SonarrEpisodeStatus.Downloaded;
        }

        return linkStatuses.Contains(SonarrEpisodeStatus.Missing)
            ? SonarrEpisodeStatus.Missing
            : SonarrEpisodeStatus.NotTracked;
    }

    public void Match(int tvdbId, int season, int episode, SonarrEpisodeStatuses sonarrStatuses, MatchOrigin origin, bool hasIslTranslation = false)
    {
        MatchMultiple([TvdbEpisode.Create(tvdbId, season, episode, hasIslTranslation)], sonarrStatuses, origin);
    }

    public void MatchMultiple(IReadOnlyList<TvdbEpisode> tvdbEpisodes, SonarrEpisodeStatuses sonarrStatuses, MatchOrigin origin)
    {
        ArgumentNullException.ThrowIfNull(tvdbEpisodes);
        ArgumentNullException.ThrowIfNull(sonarrStatuses);
        if (!Enum.IsDefined(origin))
        {
            throw new ArgumentOutOfRangeException(nameof(origin), origin, "Unknown match origin.");
        }

        SonarrEpisodeStatus? previousStatus = SonarrStatus;
        Dictionary<int, SonarrEpisodeStatus> storedStatuses = [];
        foreach (TvdbEpisode existing in _tvdbEpisodes)
        {
            storedStatuses.TryAdd(existing.TvdbId, existing.SonarrStatus);
        }

        foreach (TvdbEpisode tvdbEpisode in tvdbEpisodes)
        {
            tvdbEpisode.SonarrStatus = sonarrStatuses.StatusFor(
                tvdbEpisode.TvdbId,
                storedStatuses.GetValueOrDefault(tvdbEpisode.TvdbId, SonarrEpisodeStatus.NotTracked));
        }

        _domainEvents.Add(new EpisodeMatchedEvent(this));
        Matched = DateTime.UtcNow;
        MatchOrigin = origin;
        NextLookup = null;
        IsLeftUnmatched = false;
        _tvdbEpisodes.Clear();
        _tvdbEpisodes.AddRange(tvdbEpisodes);

        RaiseEpisodeMissingOnTransition(previousStatus);
    }

    public void Unmatch()
    {
        if (_tvdbEpisodes.Count > 0)
        {
            _domainEvents.Add(new EpisodeUnmatchedEvent(this));
        }

        _tvdbEpisodes.Clear();
        Matched = null;
        MatchOrigin = null;
        ResetLookupSchedule();
    }

    public void LeaveUnmatched()
    {
        Unmatch();
        IsLeftUnmatched = true;
    }

    // A program series change makes the episode a candidate for lookups again.
    internal void ClearLeftUnmatched() => IsLeftUnmatched = false;

    public void UpdateSonarrStatus(IReadOnlyDictionary<int, SonarrEpisodeStatus> sonarrStatuses)
    {
        ArgumentNullException.ThrowIfNull(sonarrStatuses);

        SonarrEpisodeStatus? previousStatus = SonarrStatus;

        foreach (TvdbEpisode tvdbEpisode in _tvdbEpisodes)
        {
            tvdbEpisode.SonarrStatus = sonarrStatuses.GetValueOrDefault(tvdbEpisode.TvdbId, SonarrEpisodeStatus.NotTracked);
        }

        RaiseEpisodeMissingOnTransition(previousStatus);

        if (previousStatus != SonarrStatus)
        {
            _domainEvents.Add(new EpisodeSonarrStatusChangedEvent(this));
        }
    }

    private void RaiseEpisodeMissingOnTransition(SonarrEpisodeStatus? previousStatus)
    {
        if (previousStatus != SonarrEpisodeStatus.Missing && SonarrStatus == SonarrEpisodeStatus.Missing)
        {
            _domainEvents.Add(new EpisodeMissingEvent(this));
        }
    }

    public void RequestDownload() => _domainEvents.Add(new EpisodeDownloadRequestedEvent(this));

    public void ScheduleLookup()
    {
        if (_tvdbEpisodes.Count > 0 || IsLeftUnmatched)
        {
            return;
        }

        _domainEvents.Add(new EpisodeLookupScheduledEvent(this));
        LookupCount++;
        NextLookup = LookupSchedule.ComputeNextLookup(LookupCount);
    }

    public void UpdateUri(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        Uri = uri;
    }

    public void UpdateExpiryDate(DateOnly? expiryDate)
    {
        ExpiryDate = NormalizeExpiryDate(expiryDate);
    }

    public void UpdateSubtitlesUri(Uri? subtitlesUri)
    {
        SubtitlesUri = subtitlesUri;
    }

    public void UpdateDescription(string description)
    {
        Description = description;
    }

    public void UpdateTitle(string title)
    {
        Title = title;

        if (_tvdbEpisodes.Count == 0)
        {
            ResetLookupSchedule();
        }
    }

    private void ResetLookupSchedule()
    {
        LookupCount = 0;
        NextLookup = null;
    }

    public bool TryResolveSonarrEpisodeIds(
        IReadOnlyDictionary<int, int> tvdbIdToSonarrEpisodeId,
        out IReadOnlyList<int> sonarrEpisodeIds)
    {
        List<int> resolved = [];
        foreach (TvdbEpisode episode in _tvdbEpisodes)
        {
            if (!tvdbIdToSonarrEpisodeId.TryGetValue(episode.TvdbId, out int sonarrId))
            {
                sonarrEpisodeIds = [];
                return false;
            }

            resolved.Add(sonarrId);
        }

        sonarrEpisodeIds = resolved;
        return _tvdbEpisodes.Count > 0;
    }

    public bool TryGetEpisodeNumber(out int number)
    {
        int? parsed = EpisodeNumberOf(Title);
        number = parsed ?? 0;
        return parsed is not null;
    }

    /// <summary>N from a title starting "Þáttur N"; null when the title has no such number.</summary>
    public static int? EpisodeNumberOf(string title)
    {
        ArgumentNullException.ThrowIfNull(title);

        string[] parts = title.Split(' ');

        if (parts.Length < 2 || !parts[0].Equals("þáttur", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return int.TryParse(parts[1], out int number) ? number : null;
    }

    public bool IsMatch(string value)
    {
        if (Title.Equals(value, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string title = Title;

        Match match = PrefixRegex().Match(title);

        if (match.Success)
        {
            title = title[match.Value.Length..].Trim();
        }

        return title.EqualsSanitized(value);
    }

    public static bool IsPartTwo(string title)
    {
        return PartTwoSuffixRegex().IsMatch(title);
    }

    public static string GetBaseTitle(string title)
    {
        Match match = PartSuffixRegex().Match(title);
        return match.Success ? title[..match.Index] : title;
    }

    public static string ToPartOneTitle(string title)
    {
        return PartTwoSuffixRegex().Replace(title, m =>
        {
            string separator = m.Groups[1].Value;
            bool isUpperCase = char.IsUpper(m.Groups[2].Value[0]);
            string fyrri = isUpperCase ? "Fyrri" : "fyrri";
            return $"{separator}{fyrri} hluti";
        });
    }

    [GeneratedRegex(@"^(((\d+\. ?)?(N|n)ýr (þ|Þ)áttur: )|(\d+. (þ|Þ)áttur: )|((Þ|þ)áttur \d+: )|(\d+. (k|K)afli: )|(\d+.))")]
    private static partial Regex PrefixRegex();

    [GeneratedRegex(@"(, | - )(s|S)(íðari|einni) hluti$")]
    private static partial Regex PartTwoSuffixRegex();

    [GeneratedRegex(@"(, | - )([fFsS])(yrri|íðari|einni) hluti$")]
    private static partial Regex PartSuffixRegex();
}