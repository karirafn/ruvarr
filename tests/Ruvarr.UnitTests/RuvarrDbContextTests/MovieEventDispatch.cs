using Microsoft.EntityFrameworkCore;

using Ruvarr.Abstractions;
using Ruvarr.Contracts;
using Ruvarr.Programs.Domain;
using Ruvarr.Programs.Events;
using Ruvarr.Testing.Builders;

using Shouldly;

namespace Ruvarr.UnitTests.RuvarrDbContextTests;

public sealed class MovieEventDispatch
{
    [Fact]
    public async Task DispatchesMovieMissingEvent_AndClearsIt()
    {
        // Arrange
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        RecordingHandler handler = new();
        ServiceCollection services = new();
        services.AddDbContext<RuvarrDbContext>(options => options.UseInMemoryDatabase(Guid.NewGuid().ToString()));
        services.AddSingleton<IDomainEventHandler<MovieMissingEvent>>(handler);
        await using ServiceProvider provider = services.BuildServiceProvider();
        await using AsyncServiceScope scope = provider.CreateAsyncScope();
        RuvarrDbContext dbContext = scope.ServiceProvider.GetRequiredService<RuvarrDbContext>();
        TmdbMovie movie = new TmdbMovieBuilder().Build();
        dbContext.Set<TmdbMovie>().Add(movie);
        movie.UpdateRadarrStatus(RadarrMovieLookup.Held(RadarrMovieStatus.Missing));

        // Act
        await dbContext.SaveChangesAsync(cancellationToken);

        // Assert
        handler.Handled.ShouldHaveSingleItem().Movie.ShouldBeSameAs(movie);
        movie.DomainEvents.ShouldBeEmpty();
    }

    private sealed class RecordingHandler : IDomainEventHandler<MovieMissingEvent>
    {
        public List<MovieMissingEvent> Handled { get; } = [];

        public Task Handle(MovieMissingEvent @event, CancellationToken cancellationToken)
        {
            Handled.Add(@event);
            return Task.CompletedTask;
        }
    }
}