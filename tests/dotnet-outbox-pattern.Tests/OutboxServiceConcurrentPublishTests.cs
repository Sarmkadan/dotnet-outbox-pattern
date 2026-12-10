#nullable enable

using System.Data.Common;
using DotnetOutboxPattern.Data;
using DotnetOutboxPattern.Domain;
using DotnetOutboxPattern.Services;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace DotnetOutboxPattern.Tests;

/// <summary>
/// Verifies that concurrent publishes sharing an idempotency key are deduplicated by the unique index
/// instead of surfacing a repository exception. Uses SQLite in-memory with one DbContext per publisher.
/// </summary>
public sealed class OutboxServiceConcurrentPublishTests : IDisposable
{
    private readonly string _connectionString;

    // Keeps the shared-cache in-memory database alive for the lifetime of the test.
    private readonly SqliteConnection _keeper;

    /// <summary>
    /// Initializes a new instance of the <see cref="OutboxServiceConcurrentPublishTests"/> class
    /// and creates the schema in a fresh shared in-memory SQLite database.
    /// </summary>
    public OutboxServiceConcurrentPublishTests()
    {
        _connectionString = $"Data Source=file:{Guid.NewGuid():N};Mode=Memory;Cache=Shared";
        _keeper = new SqliteConnection(_connectionString);
        _keeper.Open();

        using var context = CreateContext();
        context.Database.EnsureCreated();
    }

    /// <summary>
    /// Tests that two concurrent <see cref="OutboxService.PublishEventAsync(PublishableEvent, CancellationToken)"/> calls
    /// with the same idempotency key on separate contexts both return the same message and store exactly one row.
    /// </summary>
    [Fact]
    public async Task PublishEventAsync_ConcurrentSameIdempotencyKeyOnSeparateContexts_ReturnsSameMessageAndStoresOneRow()
    {
        const string idempotencyKey = "order-42-created";

        // Both publishers must read "no such key" before either inserts, otherwise the second
        // call would simply find the first row and never reach the unique index.
        var gate = new DedupLookupGate(participants: 2);
        using var contextA = CreateContext(gate);
        using var contextB = CreateContext(gate);
        var serviceA = CreateService(contextA);
        var serviceB = CreateService(contextB);

        var publishA = BuildPublishable(idempotencyKey);
        var publishB = BuildPublishable(idempotencyKey);

        var results = await Task.WhenAll(
            serviceA.PublishEventAsync(publishA),
            serviceB.PublishEventAsync(publishB));

        results[0].Id.Should().Be(results[1].Id);

        using var verifyContext = CreateContext();
        var rowCount = await verifyContext.OutboxMessages.CountAsync(m => m.IdempotencyKey == idempotencyKey);
        rowCount.Should().Be(1);
    }

    /// <summary>
    /// Releases the keeper connection so the in-memory database is dropped.
    /// </summary>
    public void Dispose()
    {
        _keeper.Dispose();
    }

    private OutboxDbContext CreateContext(DedupLookupGate? gate = null)
    {
        var builder = new DbContextOptionsBuilder<OutboxDbContext>()
            .UseSqlite(_connectionString);
        if (gate is not null)
        {
            builder.AddInterceptors(gate);
        }

        var options = builder.Options;

        return new OutboxDbContext(options);
    }

    private static OutboxService CreateService(OutboxDbContext context)
    {
        return new OutboxService(
            new OutboxRepository(context),
            NullLogger<OutboxService>.Instance,
            new SystemTextJsonOutboxSerializer());
    }

    private static PublishableEvent BuildPublishable(string idempotencyKey)
    {
        return new PublishableEvent
        {
            Event = new EntityCreatedEvent { EntityId = "order-42", EntityType = "Order" },
            Topic = "orders.created",
            IdempotencyKey = idempotencyKey
        };
    }

    /// <summary>
    /// Holds each idempotency-key lookup until the expected number of publishers have run it.
    /// </summary>
    private sealed class DedupLookupGate : DbCommandInterceptor
    {
        private readonly int _participants;
        private readonly TaskCompletionSource _allArrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrivals;

        /// <summary>
        /// Initializes a new instance of the <see cref="DedupLookupGate"/> class.
        /// </summary>
        /// <param name="participants">The number of lookups to wait for before releasing them all.</param>
        public DedupLookupGate(int participants)
        {
            _participants = participants;
        }

        /// <inheritdoc />
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("IdempotencyKey", StringComparison.Ordinal))
            {
                if (Interlocked.Increment(ref _arrivals) == _participants)
                {
                    _allArrived.TrySetResult();
                }

                await _allArrived.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            }

            return result;
        }
    }
}
