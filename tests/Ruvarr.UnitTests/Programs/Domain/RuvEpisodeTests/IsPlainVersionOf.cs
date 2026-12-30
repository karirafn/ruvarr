using Ruvarr.Programs.Domain;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Domain.RuvEpisodeTests;

public sealed class IsPlainVersionOf
{
    private const string English = "Show (with English subtitles)";
    private const string Plain = "Show";

    private static RuvEpisode Linked(string programName, params int[] tvdbIds)
    {
        RuvEpisode episode = new RuvEpisodeBuilder().WithProgram(new RuvProgramBuilder().WithName(programName).Build()).Build();
        if (tvdbIds.Length > 0)
        {
            episode.MatchMultiple(
                [.. tvdbIds.Select((id, i) => TvdbEpisode.Create(id, 1, i + 1))], SonarrStatuses.NotTracked, MatchOrigin.Manual);
        }

        return episode;
    }

    private static RuvEpisode OfMovie(string programName, int tmdbId)
    {
        RuvProgram program = new RuvProgramBuilder().WithName(programName).Build();
        program.MatchTmdb(new TmdbMovieBuilder().WithId(tmdbId).Build());
        return new RuvEpisodeBuilder().WithProgram(program).Build();
    }

    [Theory]
    [InlineData(new[] { 1 }, new[] { 1 }, true)]
    [InlineData(new[] { 1 }, new[] { 1, 2 }, true)]
    [InlineData(new[] { 1, 2 }, new[] { 1 }, false)]
    [InlineData(new[] { 1 }, new[] { 2 }, false)]
    [InlineData(new int[0], new[] { 1 }, false)]
    [InlineData(new int[0], new int[0], false)]
    public void NeedsEveryTvdbLinkOfTheEnglishEpisode(int[] englishLinks, int[] plainLinks, bool expected) =>
        Linked(Plain, plainLinks).IsPlainVersionOf(Linked(English, englishLinks)).ShouldBe(expected);

    [Theory]
    [InlineData(English, English)]
    [InlineData(Plain, Plain)]
    [InlineData(English, Plain)]
    public void IsFalse_UnlessAPlainEpisodeIsComparedWithAnEnglishOne(string name, string otherName) =>
        Linked(name, 1).IsPlainVersionOf(Linked(otherName, 1)).ShouldBeFalse();

    [Theory]
    [InlineData(771, true)]
    [InlineData(772, false)]
    public void OfAMovie_NeedsTheSameTmdbMovie(int plainTmdbId, bool expected) =>
        OfMovie(Plain, plainTmdbId).IsPlainVersionOf(OfMovie(English, 771)).ShouldBe(expected);
}
