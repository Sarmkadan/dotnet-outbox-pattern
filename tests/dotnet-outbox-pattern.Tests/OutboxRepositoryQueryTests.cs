#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using DotnetOutboxPattern.Data;
using DotnetOutboxPattern.Domain;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace DotnetOutboxPattern.Tests;

/// <summary>
/// Direct tests of the query methods on <see cref="OutboxRepository"/> against an in-memory
/// SQLite database. Each test seeds rows with explicit timestamps so ordering and boundary
/// behaviour is deterministic. The batch-claiming methods are SQL Server-only and are covered
/// elsewhere, so they are not exercised here.
/// </summary>
public sealed class OutboxRepositoryQueryTests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);

    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<OutboxDbContext> _dbOptions;

    public OutboxRepositoryQueryTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        _dbOptions = new DbContextOptionsBuilder<OutboxDbContext>()
            .UseSqlite(_connection)
            .Options;

        using var context = new OutboxDbContext(_dbOptions);
        context.Database.EnsureCreated();
    }

    public void Dispose() => _connection.Dispose();

    private OutboxDbContext NewContext() => new(_dbOptions);

    private async Task SeedAsync(params OutboxMessage[] messages)
    {
        using var context = NewContext();
        context.OutboxMessages.AddRange(messages);
        await context.SaveChangesAsync();
    }

    private static OutboxMessage NewMessage(string idempotencyKey, DateTime createdAt, int priority = 0, string? partitionKey = null) => new()
    {
        IdempotencyKey = idempotencyKey,
        AggregateId = "order-42",
        AggregateType = "Order",
        EventType = EventType.Created,
        EventData = "{\"orderId\":42}",
        EventTypeName = "OrderCreated",
        Topic = "orders",
        MaxPublishAttempts = 3,
        CreatedAt = createdAt,
        Priority = priority,
        PartitionKey = partitionKey
    };

    [Fact]
    public async Task GetPendingMessagesAsync_OrdersByPriorityDescThenCreatedAtAsc_ReturnsExpectedOrder()
    {
        await SeedAsync(
            NewMessage("low-old", T0.AddMinutes(-10), priority: 0),
            NewMessage("high-new", T0.AddMinutes(2), priority: 5),
            NewMessage("high-old", T0.AddMinutes(1), priority: 5),
            NewMessage("mid", T0.AddMinutes(-1), priority: 1));

        using var context = NewContext();
        var repository = new OutboxRepository(context);

        var result = await repository.GetPendingMessagesAsync(batchSize: 10);

        result.Select(m => m.IdempotencyKey).Should().Equal("high-old", "high-new", "mid", "low-old");
    }

    [Fact]
    public async Task GetPendingMessagesAsync_ExcludesLockedNonPendingAndFutureScheduledRows()
    {
        var eligible = NewMessage("eligible", T0);

        var locked = NewMessage("locked", T0);
        locked.IsLocked = true;
        locked.LockExpiresAt = DateTime.UtcNow.AddMinutes(5);

        var futureScheduled = NewMessage("future", T0);
        futureScheduled.ScheduledFor = DateTime.UtcNow.AddHours(1);

        var pastScheduled = NewMessage("past-scheduled", T0.AddMinutes(1));
        pastScheduled.ScheduledFor = DateTime.UtcNow.AddHours(-1);

        var processing = NewMessage("processing", T0);
        processing.State = OutboxMessageState.Processing;

        var published = NewMessage("published", T0);
        published.State = OutboxMessageState.Published;

        await SeedAsync(eligible, locked, futureScheduled, pastScheduled, processing, published);

        using var context = NewContext();
        var repository = new OutboxRepository(context);

        var result = await repository.GetPendingMessagesAsync(batchSize: 10);

        result.Select(m => m.IdempotencyKey).Should().BeEquivalentTo(new[] { "eligible", "past-scheduled" });
    }

    [Fact]
    public async Task GetPendingMessagesAsync_RespectsBatchSize_ReturnsOnlyFirstRowsInOrder()
    {
        await SeedAsync(
            NewMessage("m1", T0.AddMinutes(1)),
            NewMessage("m2", T0.AddMinutes(2)),
            NewMessage("m3", T0.AddMinutes(3)),
            NewMessage("m4", T0.AddMinutes(4)),
            NewMessage("m5", T0.AddMinutes(5)));

        using var context = NewContext();
        var repository = new OutboxRepository(context);

        var result = await repository.GetPendingMessagesAsync(batchSize: 2);

        result.Select(m => m.IdempotencyKey).Should().Equal("m1", "m2");
    }

    [Fact]
    public async Task GetPendingByPartitionAsync_ReturnsOnlyRequestedPartitionInCreatedAtOrder()
    {
        await SeedAsync(
            NewMessage("a-late", T0.AddMinutes(3), partitionKey: "a"),
            NewMessage("b-early", T0.AddMinutes(1), partitionKey: "b"),
            NewMessage("a-early", T0.AddMinutes(1), partitionKey: "a"),
            NewMessage("a-mid", T0.AddMinutes(2), partitionKey: "a"),
            NewMessage("unpartitioned", T0, partitionKey: null));

        using var context = NewContext();
        var repository = new OutboxRepository(context);

        var result = await repository.GetPendingByPartitionAsync("a", batchSize: 10);

        result.Select(m => m.IdempotencyKey).Should().Equal("a-early", "a-mid", "a-late");
    }

    [Fact]
    public async Task GetScheduledMessagesAsync_ExcludesUnscheduledRows()
    {
        var unscheduled = NewMessage("unscheduled", T0);

        var due = NewMessage("due", T0);
        due.ScheduledFor = DateTime.UtcNow.AddHours(-1);

        await SeedAsync(unscheduled, due);

        using var context = NewContext();
        var repository = new OutboxRepository(context);

        var result = await repository.GetScheduledMessagesAsync(batchSize: 10);

        result.Select(m => m.IdempotencyKey).Should().Equal("due");
    }

    [Fact]
    public async Task GetExpiredLocksAsync_ReturnsOnlyLockedRowsWhoseLockHasExpired()
    {
        var expired = NewMessage("expired", T0);
        expired.IsLocked = true;
        expired.LockExpiresAt = DateTime.UtcNow.AddMinutes(-1);

        var active = NewMessage("active", T0);
        active.IsLocked = true;
        active.LockExpiresAt = DateTime.UtcNow.AddMinutes(10);

        var unlockedWithPastExpiry = NewMessage("unlocked", T0);
        unlockedWithPastExpiry.IsLocked = false;
        unlockedWithPastExpiry.LockExpiresAt = DateTime.UtcNow.AddMinutes(-1);

        var lockedWithoutExpiry = NewMessage("no-expiry", T0);
        lockedWithoutExpiry.IsLocked = true;
        lockedWithoutExpiry.LockExpiresAt = null;

        await SeedAsync(expired, active, unlockedWithPastExpiry, lockedWithoutExpiry);

        using var context = NewContext();
        var repository = new OutboxRepository(context);

        var result = await repository.GetExpiredLocksAsync();

        result.Select(m => m.IdempotencyKey).Should().Equal("expired");
    }

    [Fact]
    public async Task GetOldestPendingMessageCreatedAtAsync_IgnoresLockedRows()
    {
        var lockedOldest = NewMessage("locked-oldest", T0.AddMinutes(-10));
        lockedOldest.IsLocked = true;
        lockedOldest.LockExpiresAt = DateTime.UtcNow.AddMinutes(5);

        var publishedOlder = NewMessage("published-older", T0.AddMinutes(-20));
        publishedOlder.State = OutboxMessageState.Published;

        var expectedOldest = NewMessage("oldest-unlocked", T0.AddMinutes(-5));

        await SeedAsync(lockedOldest, publishedOlder, expectedOldest, NewMessage("newer", T0));

        using var context = NewContext();
        var repository = new OutboxRepository(context);

        var result = await repository.GetOldestPendingMessageCreatedAtAsync();

        result.Should().Be(expectedOldest.CreatedAt);
    }

    [Fact]
    public async Task GetOldestPendingMessageCreatedAtAsync_EmptyTable_ReturnsNull()
    {
        using var context = NewContext();
        var repository = new OutboxRepository(context);

        var result = await repository.GetOldestPendingMessageCreatedAtAsync();

        result.Should().BeNull();
    }

    [Fact]
    public async Task DeleteArchivedMessagesAsync_DeletesOnlyArchivedRowsPublishedBeforeCutoff()
    {
        var cutoff = T0;

        var archivedBefore = NewMessage("archived-before", T0.AddDays(-30));
        archivedBefore.State = OutboxMessageState.Archived;
        archivedBefore.PublishedAt = cutoff.AddDays(-1);

        var archivedAtCutoff = NewMessage("archived-at-cutoff", T0.AddDays(-30));
        archivedAtCutoff.State = OutboxMessageState.Archived;
        archivedAtCutoff.PublishedAt = cutoff;

        var archivedAfter = NewMessage("archived-after", T0.AddDays(-30));
        archivedAfter.State = OutboxMessageState.Archived;
        archivedAfter.PublishedAt = cutoff.AddDays(1);

        var archivedNoPublishedAt = NewMessage("archived-no-published-at", T0.AddDays(-30));
        archivedNoPublishedAt.State = OutboxMessageState.Archived;
        archivedNoPublishedAt.PublishedAt = null;

        var publishedBefore = NewMessage("published-before", T0.AddDays(-30));
        publishedBefore.State = OutboxMessageState.Published;
        publishedBefore.PublishedAt = cutoff.AddDays(-1);

        await SeedAsync(archivedBefore, archivedAtCutoff, archivedAfter, archivedNoPublishedAt, publishedBefore);

        int deleted;
        using (var context = NewContext())
        {
            var repository = new OutboxRepository(context);
            deleted = await repository.DeleteArchivedMessagesAsync(cutoff);
        }

        deleted.Should().Be(1);

        using var verify = NewContext();
        var remaining = await new OutboxRepository(verify).GetAllAsync();
        remaining.Select(m => m.IdempotencyKey).Should().BeEquivalentTo(
            new[] { "archived-at-cutoff", "archived-after", "archived-no-published-at", "published-before" });
    }

    [Fact]
    public async Task UpdateAsync_SameKeyAlreadyTracked_DetachesStaleInstanceAndPersistsUpdate()
    {
        using var context = NewContext();
        var repository = new OutboxRepository(context);

        var original = await repository.AddAsync(NewMessage("update-me", T0));

        // A second instance with the same Id, as a caller would hold after re-reading or rebuilding the message.
        var updated = NewMessage("update-me", T0);
        updated.Id = original.Id;
        updated.State = OutboxMessageState.Published;
        updated.PublishedAt = T0.AddMinutes(1);

        await repository.UpdateAsync(updated);

        context.Entry(original).State.Should().Be(EntityState.Detached);

        using var verify = NewContext();
        var persisted = await new OutboxRepository(verify).GetByIdAsync(original.Id);
        persisted.Should().NotBeNull();
        persisted!.State.Should().Be(OutboxMessageState.Published);
        persisted.PublishedAt.Should().Be(updated.PublishedAt);
    }

    [Fact]
    public async Task GetByDateRangeAsync_IncludesRowsExactlyAtBothBounds()
    {
        var start = T0;
        var end = T0.AddHours(1);

        await SeedAsync(
            NewMessage("before-start", start.AddSeconds(-1)),
            NewMessage("at-start", start),
            NewMessage("inside", start.AddMinutes(30)),
            NewMessage("at-end", end),
            NewMessage("after-end", end.AddSeconds(1)));

        using var context = NewContext();
        var repository = new OutboxRepository(context);

        var result = await repository.GetByDateRangeAsync(start, end);

        result.Select(m => m.IdempotencyKey).Should().Equal("at-start", "inside", "at-end");
    }
}
