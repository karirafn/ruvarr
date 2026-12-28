using Microsoft.EntityFrameworkCore;

using Ruvarr.Abstractions;
using Ruvarr.Downloads;
using Ruvarr.Downloads.Domain;
using Ruvarr.Downloads.Events;
using Ruvarr.Programs.Domain;
using Ruvarr.Programs.Events;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.RuvarrDbContextTests;

public sealed class SaveChangesAsync
{
    [Fact]
    public async Task DispatchesDomainEvents_AfterSavingChanges()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        string connectionString = $"Data Source={Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.db")}";
        bool programExistedWhenHandlerRan = false;
        SpyEventHandler spy = new(connectionString, saved => programExistedWhenHandlerRan = saved);

        ServiceCollection services = new();
        services.AddDbContext<RuvarrDbContext>(options =>
            options.UseSqlite(connectionString)
                   .UseSnakeCaseNamingConvention());
        services.AddSingleton(spy);
        services.AddSingleton<IDomainEventHandler<ProgramCreatedEvent>>(sp => sp.GetRequiredService<SpyEventHandler>());

        await using ServiceProvider provider = services.BuildServiceProvider();
        await using AsyncServiceScope scope = provider.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        await dbContext.Database.EnsureCreatedAsync(cancellationToken);

        RuvProgram program = RuvProgram.Create(1, "RÚV1", "Test", null, multipleEpisodes: true);
        dbContext.Set<RuvProgram>().Add(program);

        // Act
        await dbContext.SaveChangesAsync(cancellationToken);

        // Assert
        spy.WasInvoked.ShouldBeTrue("Event handler should have been invoked");
        programExistedWhenHandlerRan.ShouldBeTrue("Changes should be saved to DB before domain events are dispatched");
    }

    [Fact]
    public async Task DispatchesEventRaisedByHandler_Once()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        CountingEventHandler<ProgramMonitoredStatusChangedEvent> counter = new();

        ServiceCollection services = new();
        services.AddDbContext<RuvarrDbContext>(options =>
            options.UseSqlite($"Data Source={Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.db")}")
                   .UseSnakeCaseNamingConvention());
        services.AddSingleton<IDomainEventHandler<ProgramCreatedEvent>, MonitorCreatedProgramHandler>();
        services.AddSingleton<IDomainEventHandler<ProgramMonitoredStatusChangedEvent>>(counter);

        await using ServiceProvider provider = services.BuildServiceProvider();
        await using AsyncServiceScope scope = provider.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        await dbContext.Database.EnsureCreatedAsync(cancellationToken);

        RuvProgram program = RuvProgram.Create(1, "RÚV1", "Test", null, multipleEpisodes: true);
        dbContext.Set<RuvProgram>().Add(program);

        // Act
        await dbContext.SaveChangesAsync(cancellationToken);

        // Assert
        counter.Handled.ShouldHaveSingleItem().RuvId.ShouldBe(1);
    }

    [Fact]
    public async Task DispatchesDownloadRetryScheduledEvent_Once_WhenDownloadOfFailedItemRequested()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        CountingEventHandler<DownloadRetryScheduledEvent> counter = new();

        ServiceCollection services = new();
        services.AddDbContext<RuvarrDbContext>(options =>
            options.UseSqlite($"Data Source={Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.db")}")
                   .UseSnakeCaseNamingConvention());
        services.AddScoped<IDomainEventHandler<EpisodeDownloadRequestedEvent>, EpisodeDownloadRequestedEventHandler>();
        services.AddSingleton<IDomainEventHandler<DownloadRetryScheduledEvent>>(counter);

        await using ServiceProvider provider = services.BuildServiceProvider();
        await using AsyncServiceScope scope = provider.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        await dbContext.Database.EnsureCreatedAsync(cancellationToken);

        RuvProgram program = RuvProgram.Create(1, "RÚV1", "Test", null, multipleEpisodes: true);
        dbContext.Set<RuvProgram>().Add(program);
        await dbContext.SaveChangesAsync(cancellationToken);
        program.TryAddEpisode("EP001", new Uri("https://example.com/ep.mp4"), "Episode", "Description", DateTime.UtcNow, TimeSpan.FromMinutes(30));
        await dbContext.SaveChangesAsync(cancellationToken);
        RuvEpisode episode = program.Episodes[0];
        DownloadQueueItem item = new DownloadQueueItemBuilder().WithEpisode(episode).Failed("network error").Build();
        dbContext.Set<DownloadQueueItem>().Add(item);
        await dbContext.SaveChangesAsync(cancellationToken);

        episode.RequestDownload();

        // Act
        await dbContext.SaveChangesAsync(cancellationToken);

        // Assert
        counter.Handled.ShouldHaveSingleItem().Item.ShouldBeSameAs(item);
    }

    private sealed class MonitorCreatedProgramHandler : IDomainEventHandler<ProgramCreatedEvent>
    {
        public Task Handle(ProgramCreatedEvent @event, CancellationToken cancellationToken)
        {
            @event.Program.SetMonitoredStatus(!@event.Program.IsMonitored);
            return Task.CompletedTask;
        }
    }

    private sealed class CountingEventHandler<TEvent> : IDomainEventHandler<TEvent>
        where TEvent : IDomainEvent
    {
        public List<TEvent> Handled { get; } = [];

        public Task Handle(TEvent @event, CancellationToken cancellationToken)
        {
            Handled.Add(@event);
            return Task.CompletedTask;
        }
    }

    private sealed class SpyEventHandler(string connectionString, Action<bool> reportSaveStatus) : IDomainEventHandler<ProgramCreatedEvent>
    {
        public bool WasInvoked { get; private set; }

        public async Task Handle(ProgramCreatedEvent @event, CancellationToken cancellationToken)
        {
            WasInvoked = true;

            DbContextOptionsBuilder<RuvarrDbContext> optionsBuilder = new();
            optionsBuilder.UseSqlite(connectionString)
                          .UseSnakeCaseNamingConvention();

            await using ServiceProvider verifyProvider = new ServiceCollection().BuildServiceProvider();
            await using RuvarrDbContext verifyContext = new(optionsBuilder.Options, verifyProvider);
            bool exists = await verifyContext.Set<RuvProgram>().AnyAsync(p => p.RuvId == 1, cancellationToken);
            reportSaveStatus(exists);
        }
    }
}
