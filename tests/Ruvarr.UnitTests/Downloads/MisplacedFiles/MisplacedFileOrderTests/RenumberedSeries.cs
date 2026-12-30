using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.MisplacedFiles;
using Ruvarr.Infrastructure.Sonarr.Models;
using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;

namespace Ruvarr.UnitTests.Downloads.MisplacedFiles.MisplacedFileOrderTests;

// A series as Ruvarr and Sonarr see it: RÚV episodes with their download items, and Sonarr's episode list.
internal sealed class RenumberedSeries
{
    public const string Ruv = "RUV";

    private readonly RuvProgram _program = new RuvProgramBuilder().WithRuvId(1).WithMultipleEpisodes().Build();
    private readonly RuvProgram _englishProgram = new RuvProgramBuilder()
        .WithRuvId(2).WithName("name (with English subtitles)").WithMultipleEpisodes().Build();
    private readonly List<RuvEpisode> _episodes = [];
    private readonly List<DownloadQueueItem> _items = [];
    private readonly Dictionary<int, SonarrEpisode> _sonarr = [];
    private DateTime _lastCreated = DateTime.MinValue;

    public RenumberedSeries()
    {
        _program.MatchTvdb(new TvdbSeriesBuilder().WithId(5000).Build());
    }

    public RuvEpisode Episode(int tvdbId, DateTime? firstRun = null) => Episode([tvdbId], firstRun);

    public RuvEpisode Episode(int[] tvdbIds, DateTime? firstRun = null) => Add(_program, tvdbIds, firstRun);

    public RuvEpisode EnglishEpisode(int[] tvdbIds, DateTime? firstRun = null) => Add(_englishProgram, tvdbIds, firstRun);

    private RuvEpisode Add(RuvProgram program, int[] tvdbIds, DateTime? firstRun)
    {
        RuvEpisode episode = RuvEpisode.Create(
            program, $"ep{tvdbIds[0]}", new Uri("http://test.com"), $"Episode {tvdbIds[0]}", "",
            firstRun ?? new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), TimeSpan.FromMinutes(30));
        episode.MatchMultiple(
            [.. tvdbIds.Select((id, i) => TvdbEpisode.Create(id, 1, i + 1))],
            SonarrStatuses.NotTracked,
            MatchOrigin.Automatic);
        _episodes.Add(episode);
        return episode;
    }

    // A Complete item whose import Sonarr confirmed, recording the given TVDB ids at the given slots.
    public DownloadQueueItem Imported(RuvEpisode episode, params (int TvdbId, int Season, int Number)[] slots)
    {
        DownloadQueueItem item = AwaitingImport(episode, slots);
        item.ClearAwaitingImport();
        return item;
    }

    public DownloadQueueItem Imported(RuvEpisode episode, int tvdbId, int number) => Imported(episode, (tvdbId, 1, number));

    // A Complete item whose import Sonarr accepted but Ruvarr has not yet confirmed.
    public DownloadQueueItem AwaitingImport(RuvEpisode episode, params (int TvdbId, int Season, int Number)[] slots)
    {
        while (DateTime.UtcNow <= _lastCreated)
        {
            Thread.SpinWait(10);
        }

        DownloadQueueItem item = DownloadQueueItem.Create(episode);
        _lastCreated = item.Created;
        item.MarkDownloading();
        item.MarkImportRequested([.. slots.Select(s => new ImportedEpisode(s.TvdbId, s.Season, s.Number))]);
        item.MarkDownloaded();
        _items.Add(item);
        return item;
    }

    // Sonarr's current numbering of a TVDB id, with the release group of the file at that slot (null: no file).
    public void InSonarr(int tvdbId, int number, string? releaseGroup = null, int season = 1)
    {
        int fileId = releaseGroup is null ? 0 : 1000 + tvdbId;
        _sonarr[tvdbId] = new SonarrEpisode(
            Id: 200 + tvdbId, SeriesId: 42, TvdbId: tvdbId, SeasonNumber: season, EpisodeNumber: number,
            HasFile: releaseGroup is not null, Monitored: true,
            EpisodeFileId: fileId,
            EpisodeFile: releaseGroup is null ? null : new SonarrEpisodeFile(fileId, releaseGroup));
    }

    public IReadOnlySet<int> MisplacedEpisodeFileIds() =>
        MisplacedFileOrder.MisplacedEpisodeFileIds(_episodes, _items, [.. _sonarr.Values]);

    public IReadOnlyList<Redownload> Next() => MisplacedFileOrder.Next(_episodes, _items, [.. _sonarr.Values]);
}
