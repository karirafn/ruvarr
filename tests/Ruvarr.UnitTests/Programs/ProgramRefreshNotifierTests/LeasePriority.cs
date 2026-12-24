using Ruvarr.Abstractions;
using Ruvarr.ProgramRefreshQueue.Notifiers;

using Shouldly;

namespace Ruvarr.UnitTests.Programs.ProgramRefreshNotifierTests;

public sealed class LeasePriority
{
    [Fact]
    public void WhenEnqueued_LeaseIsNotPriority()
    {
        // Arrange
        ProgramRefreshNotifier sut = new(TimeProvider.System);
        sut.Enqueue(1, "Program A");

        // Act
        using IQueueLease lease = sut.TryLeaseNext().ShouldNotBeNull();

        // Assert
        lease.IsPriority.ShouldBeFalse();
    }

    [Fact]
    public void WhenPriorityEnqueuedAsNewEntry_LeaseIsPriority()
    {
        // Arrange
        ProgramRefreshNotifier sut = new(TimeProvider.System);
        sut.PriorityEnqueue(1, "Program A");

        // Act
        using IQueueLease lease = sut.TryLeaseNext().ShouldNotBeNull();

        // Assert
        lease.IsPriority.ShouldBeTrue();
    }

    [Fact]
    public void WhenPendingEntryIsPriorityEnqueued_LeaseIsPriority()
    {
        // Arrange
        ProgramRefreshNotifier sut = new(TimeProvider.System);
        sut.Enqueue(1, "Program A");
        sut.Enqueue(2, "Program B");
        sut.PriorityEnqueue(2, "Program B");

        // Act
        using IQueueLease lease = sut.TryLeaseNext().ShouldNotBeNull();

        // Assert
        lease.RuvId.ShouldBe(2);
        lease.IsPriority.ShouldBeTrue();
    }

    [Fact]
    public void WhenPriorityEntryIsEnqueuedAgain_LeaseStaysPriority()
    {
        // Arrange
        ProgramRefreshNotifier sut = new(TimeProvider.System);
        sut.PriorityEnqueue(1, "Program A");
        sut.Enqueue(1, "Program A");

        // Act
        using IQueueLease lease = sut.TryLeaseNext().ShouldNotBeNull();

        // Assert
        lease.IsPriority.ShouldBeTrue();
    }

    [Fact]
    public void WhenRefreshedAgainWhileProcessing_FollowUpLeaseIsPriority()
    {
        // Arrange
        ProgramRefreshNotifier sut = new(TimeProvider.System);
        sut.Enqueue(1, "Program A");
        IQueueLease first = sut.TryLeaseNext().ShouldNotBeNull();
        sut.MarkProcessing(1);
        sut.PriorityEnqueue(1, "Program A");
        first.Dispose();

        // Act
        using IQueueLease followUp = sut.TryLeaseNext().ShouldNotBeNull();

        // Assert
        followUp.RuvId.ShouldBe(1);
        followUp.IsPriority.ShouldBeTrue();
    }
}
