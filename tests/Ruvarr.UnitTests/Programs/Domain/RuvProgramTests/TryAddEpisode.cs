using Ruvarr.Programs.Domain;
using Ruvarr.Programs.Events;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.Domain.RuvProgramTests;

public sealed class TryAddEpisode
{
    [Fact]
    public void ReturnsTrueAndAddsEpisodeWhenIdIsNew()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();

        // Act
        bool result = sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));

        // Assert
        result.ShouldBeTrue();
        sut.Episodes.ShouldHaveSingleItem();
    }

    [Fact]
    public void ReturnsFalseAndDoesNotAddWhenIdAlreadyExists()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));

        // Act
        bool result = sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Other Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));

        // Assert
        result.ShouldBeFalse();
        sut.Episodes.ShouldHaveSingleItem();
    }

    [Fact]
    public void UpdatesUriAndReturnsFalseWhenIdExistsWithDifferentUri()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();
        sut.TryAddEpisode("ep1", new Uri("http://test.com/old"), "Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        Uri newUri = new("http://test.com/new");

        // Act
        bool result = sut.TryAddEpisode("ep1", newUri, "Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));

        // Assert
        result.ShouldBeFalse();
        sut.Episodes.Single().Uri.ShouldBe(newUri);
    }

    [Fact]
    public void UpdatesUriAndKeepsTitleWhenTitleIsBlankAndUriDiffers()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();
        sut.TryAddEpisode("ep1", new Uri("http://test.com/old"), "Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        Uri newUri = new("http://test.com/new");

        // Act
        sut.TryAddEpisode("ep1", newUri, " ", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));

        // Assert
        RuvEpisode episode = sut.Episodes.Single();
        episode.Uri.ShouldBe(newUri);
        episode.Title.ShouldBe("Title");
    }

    [Fact]
    public void RaisesEpisodeAddedToMatchedProgramEventWhenSeriesIsMatched()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();
        sut.MatchTvdb(TvdbSeries.Create(1, "Test Series"));
        sut.ClearDomainEvents();

        // Act
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));

        // Assert
        sut.DomainEvents.ShouldContain(e => e is EpisodeAddedToMatchedProgramEvent);
        EpisodeAddedToMatchedProgramEvent raised = (EpisodeAddedToMatchedProgramEvent)sut.DomainEvents
            .Single(e => e is EpisodeAddedToMatchedProgramEvent);
        raised.RuvId.ShouldBe(sut.RuvId);
        raised.Name.ShouldBe(sut.Name);
    }

    [Fact]
    public void DoesNotRaiseEpisodeAddedToMatchedProgramEventWhenSeriesIsNotMatched()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();
        sut.ClearDomainEvents();

        // Act
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));

        // Assert
        sut.DomainEvents.ShouldNotContain(e => e is EpisodeAddedToMatchedProgramEvent);
    }

    [Fact]
    public void PassesDurationToEpisode()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();

        // Act
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(45));

        // Assert
        sut.Episodes.ShouldHaveSingleItem();
        sut.Episodes[0].Duration.ShouldBe(TimeSpan.FromMinutes(45));
    }

    [Fact]
    public void DoesNotRaiseEpisodeAddedToMatchedProgramEventForDuplicateEpisode()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();
        sut.MatchTvdb(TvdbSeries.Create(1, "Test Series"));
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        sut.ClearDomainEvents();

        // Act
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));

        // Assert
        sut.DomainEvents.ShouldNotContain(e => e is EpisodeAddedToMatchedProgramEvent);
    }

    [Fact]
    public void WhenTitleIsNull_ReturnsFalse()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().WithMultipleEpisodes().Build();

        // Act
        bool result = sut.TryAddEpisode("ep1", new Uri("http://test.com"), null, "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));

        // Assert
        result.ShouldBeFalse();
    }

    [Fact]
    public void WhenTitleIsNull_DoesNotAddEpisode()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().WithMultipleEpisodes().Build();

        // Act
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), null, "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));

        // Assert
        sut.Episodes.ShouldBeEmpty();
    }

    [Fact]
    public void WhenTitleIsWhitespace_ReturnsFalse()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().WithMultipleEpisodes().Build();

        // Act
        bool result = sut.TryAddEpisode("ep1", new Uri("http://test.com"), "   ", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));

        // Assert
        result.ShouldBeFalse();
    }

    [Fact]
    public void WhenTitleIsWhitespace_DoesNotAddEpisode()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().WithMultipleEpisodes().Build();

        // Act
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), "   ", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));

        // Assert
        sut.Episodes.ShouldBeEmpty();
    }

    [Fact]
    public void WhenTitleIsBlankAndSeriesIsMatched_DoesNotRaiseEpisodeAddedToMatchedProgramEvent()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().WithMultipleEpisodes().Build();
        sut.MatchTvdb(TvdbSeries.Create(1, "Test Series"));
        sut.ClearDomainEvents();

        // Act
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), null, "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));

        // Assert
        sut.DomainEvents.ShouldNotContain(e => e is EpisodeAddedToMatchedProgramEvent);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void WhenSingleEpisodeProgramAndTitleIsBlank_AddsEpisodeTitledWithProgramName(string? title)
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().WithName("Aleinn heima").Build();

        // Act
        bool result = sut.TryAddEpisode("ep1", new Uri("http://test.com"), title, "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));

        // Assert
        result.ShouldBeTrue();
        sut.Episodes.ShouldHaveSingleItem().Title.ShouldBe("Aleinn heima");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void WhenStoredEpisodeHasRealTitleAndIncomingTitleIsBlank_KeepsStoredTitle(string? title)
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Real Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));

        // Act
        bool result = sut.TryAddEpisode("ep1", new Uri("http://test.com"), title, "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));

        // Assert
        result.ShouldBeFalse();
        sut.Episodes.ShouldHaveSingleItem().Title.ShouldBe("Real Title");
    }

    [Fact]
    public void WhenStoredEpisodeIsTitledWithProgramNameAndRealTitleArrives_ReplacesTitle()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().WithName("Aleinn heima").Build();
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), null, "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));

        // Act
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Real Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));

        // Assert
        sut.Episodes.ShouldHaveSingleItem().Title.ShouldBe("Real Title");
    }

    [Fact]
    public void WhenIdExistsAndTitleDiffers_UpdatesStoredTitle()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Original Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));

        // Act
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Updated Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));

        // Assert
        sut.Episodes[0].Title.ShouldBe("Updated Title");
    }

    [Fact]
    public void WhenIdExistsAndTitleDiffers_ReturnsFalse()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Original Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));

        // Act
        bool result = sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Updated Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));

        // Assert
        result.ShouldBeFalse();
    }

    [Fact]
    public void WhenIdExistsAndTitleSame_LeavesEpisodeUntouched()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Same Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        sut.Episodes[0].ScheduleLookup();
        int originalLookupCount = sut.Episodes[0].LookupCount;
        DateTime? originalNextLookup = sut.Episodes[0].NextLookup;

        // Act
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Same Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));

        // Assert
        sut.Episodes[0].ShouldSatisfyAllConditions(
            () => sut.Episodes[0].LookupCount.ShouldBe(originalLookupCount),
            () => sut.Episodes[0].NextLookup.ShouldBe(originalNextLookup));
    }

    [Fact]
    public void WhenIdIsNew_StoresFileExpiresAsExpiryDate()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();

        // Act
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30), new DateOnly(2026, 12, 31));

        // Assert
        sut.Episodes.ShouldHaveSingleItem().ExpiryDate.ShouldBe(new DateOnly(2026, 12, 31));
    }

    [Fact]
    public void WhenIdIsNewAndFileExpiresIsInYear9999_StoresNoExpiryDate()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();

        // Act
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30), new DateOnly(9999, 12, 31));

        // Assert
        sut.Episodes.ShouldHaveSingleItem().ExpiryDate.ShouldBeNull();
    }

    [Theory]
    [InlineData("2027-01-15", "2027-01-15")]
    [InlineData(null, null)]
    [InlineData("9999-12-31", null)]
    public void WhenIdExists_ExpiryDateFollowsFileExpires(string? fileExpires, string? expected)
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30), new DateOnly(2026, 12, 31));
        DateOnly? served = fileExpires is null ? null : DateOnly.Parse(fileExpires, System.Globalization.CultureInfo.InvariantCulture);

        // Act
        bool result = sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30), served);

        // Assert
        result.ShouldBeFalse();
        sut.Episodes.ShouldHaveSingleItem().ExpiryDate.ShouldBe(
            expected is null ? null : DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void WhenIdIsNew_StoresSubtitlesUrl()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();

        // Act
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30), subtitlesUrl: new Uri("https://ruv.is/subs.vtt"));

        // Assert
        sut.Episodes.ShouldHaveSingleItem().SubtitlesUri.ShouldBe(new Uri("https://ruv.is/subs.vtt"));
    }

    [Theory]
    [InlineData("https://ruv.is/new-subs.vtt")]
    [InlineData(null)]
    public void WhenIdExists_SubtitlesUriFollowsSubtitlesUrl(string? served)
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30), subtitlesUrl: new Uri("https://ruv.is/subs.vtt"));
        Uri? servedUri = served is null ? null : new Uri(served);

        // Act
        bool result = sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30), subtitlesUrl: servedUri);

        // Assert
        result.ShouldBeFalse();
        sut.Episodes.ShouldHaveSingleItem().SubtitlesUri.ShouldBe(servedUri);
    }

    [Theory]
    [InlineData("New description", "Title")]
    [InlineData("", "Title")]
    [InlineData("desc", "Title")]
    [InlineData("New description", null)]
    public void WhenIdExistsAndDescriptionDiffers_UpdatesStoredDescription(string served, string? title)
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));

        // Act
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), title, served, DateTime.UtcNow, TimeSpan.FromMinutes(30));

        // Assert
        sut.Episodes.ShouldHaveSingleItem().Description.ShouldBe(served);
    }

    [Fact]
    public void WhenIdExistsAndDescriptionIsUnchanged_KeepsStoredText()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        string stored = sut.Episodes[0].Description;

        // Act
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Title", new string("Desc".AsSpan()), DateTime.UtcNow, TimeSpan.FromMinutes(30));

        // Assert
        sut.Episodes[0].Description.ShouldBeSameAs(stored);
    }

    [Fact]
    public void WhenDescriptionChangesOnUnmatchedEpisode_KeepsLookupScheduleAndRaisesNoEvent()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        RuvEpisode episode = sut.Episodes[0];
        episode.ScheduleLookup();
        int lookupCount = episode.LookupCount;
        DateTime? nextLookup = episode.NextLookup;
        sut.ClearDomainEvents();
        episode.ClearDomainEvents();

        // Act
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Title", "New description", DateTime.UtcNow, TimeSpan.FromMinutes(30));

        // Assert
        episode.ShouldSatisfyAllConditions(
            () => episode.LookupCount.ShouldBe(lookupCount),
            () => episode.NextLookup.ShouldBe(nextLookup),
            () => episode.DomainEvents.ShouldBeEmpty(),
            () => sut.DomainEvents.ShouldBeEmpty());
    }

    [Fact]
    public void WhenDescriptionChangesOnMatchedEpisode_KeepsMatch()
    {
        // Arrange
        RuvProgram sut = new RuvProgramBuilder().Build();
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Title", "Desc", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        RuvEpisode episode = sut.Episodes[0];
        episode.Match(tvdbId: 42, season: 1, episode: 3, sonarrStatuses: SonarrStatuses.NotTracked, origin: MatchOrigin.Automatic);
        DateTime? matched = episode.Matched;

        // Act
        sut.TryAddEpisode("ep1", new Uri("http://test.com"), "Title", "New description", DateTime.UtcNow, TimeSpan.FromMinutes(30));

        // Assert
        episode.ShouldSatisfyAllConditions(
            () => episode.Matched.ShouldBe(matched),
            () => episode.MatchOrigin.ShouldBe(MatchOrigin.Automatic),
            () => episode.TvdbEpisodes.ShouldHaveSingleItem().TvdbId.ShouldBe(42));
    }
}
