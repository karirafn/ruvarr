using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using NSubstitute;

using Quartz;

using Ruvarr.Abstractions;
using Ruvarr.Infrastructure.Ruv;
using Ruvarr.Infrastructure.Ruv.Models;
using Ruvarr.Jobs;
using Ruvarr.ProgramRefreshQueue.Notifiers;
using Ruvarr.Programs.Domain;
using Ruvarr.Settings;
using Ruvarr.Testing.Builders;
using Ruvarr.TvdbSeriesLookup.Notifiers;

using Shouldly;

namespace Ruvarr.UnitTests.Jobs.RuvProgramRefreshJobTests;

public sealed class ListReadFailure
{
    private readonly IJobExecutionContext _context = Substitute.For<IJobExecutionContext>();
    private readonly IRuvClient _ruv = Substitute.For<IRuvClient>();
    private readonly IServiceProvider _serviceProvider = Substitute.For<IServiceProvider>();
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();

    public ListReadFailure()
    {
        _serviceProvider.GetService(Arg.Any<Type>()).Returns(Array.Empty<object>());
        _settingsStore.Current.Returns(new RuvarrSettings { IgnoredChannels = [] });
    }

    private RuvarrDbContext CreateDbContext() => new(
        new DbContextOptionsBuilder<RuvarrDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options,
        _serviceProvider);

    private RuvProgramRefreshJob CreateJob(RuvarrDbContext dbContext) => new(
        NullLogger<RuvProgramRefreshJob>.Instance,
        _ruv,
        dbContext,
        _settingsStore,
        new ProgramRefreshNotifier(TimeProvider.System),
        new TvdbSeriesLookupNotifier(),
        Substitute.For<IDomainEventBroadcaster>());

    [Fact]
    public async Task WhenBothListsAreNull_ThrowsInvalidOperationException()
    {
        // Arrange
        _ruv.GetFeaturedTv(Arg.Any<CancellationToken>()).Returns((RuvFeaturedTv?)null);
        _ruv.GetKidsTvAsync(Arg.Any<CancellationToken>()).Returns((RuvFeaturedTv?)null);
        using RuvarrDbContext dbContext = CreateDbContext();
        RuvProgramRefreshJob sut = CreateJob(dbContext);

        // Act
        InvalidOperationException exception = await Should.ThrowAsync<InvalidOperationException>(
            async () => await sut.Execute(_context, TestContext.Current.CancellationToken));

        // Assert
        exception.Message.ShouldContain("program lists could not be read");
    }

    [Fact]
    public async Task WhenOnlyFeaturedIsNull_ContinuesWithKidsPrograms()
    {
        // Arrange
        _ruv.GetFeaturedTv(Arg.Any<CancellationToken>()).Returns((RuvFeaturedTv?)null);
        _ruv.GetKidsTvAsync(Arg.Any<CancellationToken>()).Returns(
            new RuvFeaturedTvBuilder().WithPrograms(new RuvTvProgramBuilder().WithId(7).Build()).Build());
        using RuvarrDbContext dbContext = CreateDbContext();
        RuvProgramRefreshJob sut = CreateJob(dbContext);

        // Act
        await sut.Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        (await dbContext.Set<RuvProgram>().CountAsync(TestContext.Current.CancellationToken)).ShouldBe(1);
    }

    [Fact]
    public async Task WhenOnlyKidsIsNull_ContinuesWithFeaturedPrograms()
    {
        // Arrange
        _ruv.GetKidsTvAsync(Arg.Any<CancellationToken>()).Returns((RuvFeaturedTv?)null);
        _ruv.GetFeaturedTv(Arg.Any<CancellationToken>()).Returns(
            new RuvFeaturedTvBuilder().WithPrograms(new RuvTvProgramBuilder().WithId(8).Build()).Build());
        using RuvarrDbContext dbContext = CreateDbContext();
        RuvProgramRefreshJob sut = CreateJob(dbContext);

        // Act
        await sut.Execute(_context, TestContext.Current.CancellationToken);

        // Assert
        (await dbContext.Set<RuvProgram>().CountAsync(TestContext.Current.CancellationToken)).ShouldBe(1);
    }
}
