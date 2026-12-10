#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using DotnetOutboxPattern.Domain;
using DotnetOutboxPattern.Exceptions;

namespace DotnetOutboxPattern.Data;

/// <summary>
/// Repository for managing outbox messages in the database
/// </summary>
public interface IOutboxRepository
{
    /// <summary>
    /// Adds a new outbox message to the database
    /// </summary>
    /// <param name="message">The outbox message to add.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The added outbox message.</returns>
    Task<OutboxMessage> AddAsync(OutboxMessage message, CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves a message by its ID
    /// </summary>
    /// <param name="id">The message ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The outbox message, or null if not found.</returns>
    Task<OutboxMessage?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves a message by its idempotency key for deduplication
    /// </summary>
    /// <param name="idempotencyKey">The idempotency key.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The outbox message, or null if not found.</returns>
    Task<OutboxMessage?> GetByIdempotencyKeyAsync(string idempotencyKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves pending messages that should be published, ordered by priority and creation time
    /// </summary>
    /// <param name="batchSize">Maximum number of messages to retrieve.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>List of pending outbox messages.</returns>
    Task<List<OutboxMessage>> GetPendingMessagesAsync(int batchSize, CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves pending messages for a specific partition to maintain ordering
    /// </summary>
    /// <param name="partitionKey">The partition key.</param>
    /// <param name="batchSize">Maximum number of messages to retrieve.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>List of pending outbox messages for the specified partition.</returns>
    Task<List<OutboxMessage>> GetPendingByPartitionAsync(string partitionKey, int batchSize, CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves messages scheduled for future delivery
    /// </summary>
    /// <param name="batchSize">Maximum number of messages to retrieve.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>List of scheduled outbox messages.</returns>
    Task<List<OutboxMessage>> GetScheduledMessagesAsync(int batchSize, CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves messages with expired processing locks for recovery
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>List of outbox messages with expired locks.</returns>
    Task<List<OutboxMessage>> GetExpiredLocksAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates an existing outbox message
    /// </summary>
    /// <param name="message">The outbox message to update.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task representing the update operation.</returns>
    Task UpdateAsync(OutboxMessage message, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes an outbox message
    /// </summary>
    /// <param name="id">The message ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task representing the delete operation.</returns>
    Task DeleteAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the count of pending messages
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of pending messages.</returns>
    Task<int> GetPendingCountAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the count of published messages
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of published messages.</returns>
    Task<int> GetPublishedCountAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the count of failed messages
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of failed messages.</returns>
    Task<int> GetFailedCountAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets comprehensive statistics about the outbox
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Outbox statistics.</returns>
    Task<OutboxStatistics> GetStatisticsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves all messages for a specific aggregate
    /// </summary>
    /// <param name="aggregateId">The aggregate ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>List of outbox messages for the specified aggregate.</returns>
    Task<List<OutboxMessage>> GetByAggregateIdAsync(string aggregateId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves all messages for a specific topic
    /// </summary>
    /// <param name="topic">The topic.</param>
    /// <param name="limit">Maximum number of messages to retrieve (default: 1000).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>List of outbox messages for the specified topic.</returns>
    Task<List<OutboxMessage>> GetByTopicAsync(string topic, int limit = 1000, CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves all messages with a specific correlation ID
    /// </summary>
    /// <param name="correlationId">The correlation ID.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>List of outbox messages with the specified correlation ID.</returns>
    Task<List<OutboxMessage>> GetByCorrelationIdAsync(string correlationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves all messages with a specific processing state
    /// </summary>
    /// <param name="state">The message state.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>List of outbox messages with the specified state.</returns>
    Task<List<OutboxMessage>> GetByStateAsync(OutboxMessageState state, CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves all messages created within the specified date range
    /// </summary>
    /// <param name="startDate">The start date.</param>
    /// <param name="endDate">The end date.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>List of outbox messages created within the specified date range.</returns>
    Task<List<OutboxMessage>> GetByDateRangeAsync(DateTime startDate, DateTime endDate, CancellationToken cancellationToken = default);

    /// <summary>
    /// Archives old published messages
    /// </summary>
    /// <param name="olderThan">Archive messages published before this date.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task representing the archive operation.</returns>
    Task ArchiveOldMessagesAsync(DateTime olderThan, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes archived messages older than specified date
    /// </summary>
    /// <param name="olderThan">Delete archived messages published before this date.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of deleted archived messages.</returns>
    Task<int> DeleteArchivedMessagesAsync(DateTime olderThan, CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves all outbox messages with optional limit
    /// </summary>
    /// <param name="limit">Maximum number of messages to retrieve (default: 10000).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>List of outbox messages.</returns>
    Task<List<OutboxMessage>> GetAllAsync(int limit = 10000, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the creation timestamp of the oldest pending (unprocessed) message,
    /// or <c>null</c> if there are no pending messages.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The creation timestamp of the oldest pending message, or null.</returns>
    Task<DateTime?> GetOldestPendingMessageCreatedAtAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Claims a batch of pending messages with row-level locking for competing consumers
    /// Uses SQL Server's UPDLOCK/ROWLOCK/READPAST to atomically claim messages and prevent
    /// multiple instances from processing the same messages
    /// </summary>
    /// <param name="batchSize">Maximum number of messages to claim</param>
    /// <param name="lockDurationSeconds">Duration in seconds for which messages should be locked</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>List of claimed messages that this instance should process</returns>
    Task<List<OutboxMessage>> ClaimPendingMessagesBatchAsync(int batchSize, int lockDurationSeconds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Claims pending messages for a specific partition with row-level locking
    /// </summary>
    /// <param name="partitionKey">The partition key</param>
    /// <param name="batchSize">Maximum number of messages to claim</param>
    /// <param name="lockDurationSeconds">Duration in seconds for which messages should be locked</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>List of claimed messages that this instance should process</returns>
    Task<List<OutboxMessage>> ClaimPendingMessagesByPartitionBatchAsync(string partitionKey, int batchSize, int lockDurationSeconds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Claims scheduled messages that are due for processing with row-level locking
    /// </summary>
    /// <param name="batchSize">Maximum number of messages to claim</param>
    /// <param name="lockDurationSeconds">Duration in seconds for which messages should be locked</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>List of claimed messages that this instance should process</returns>
    Task<List<OutboxMessage>> ClaimScheduledMessagesBatchAsync(int batchSize, int lockDurationSeconds, CancellationToken cancellationToken = default);
}

/// <summary>
/// Default implementation of IOutboxRepository using Entity Framework Core
/// </summary>
public sealed class OutboxRepository : IOutboxRepository
{
    private readonly OutboxDbContext _context;
    private readonly ILogger<OutboxRepository> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="OutboxRepository"/> class.
    /// </summary>
    /// <param name="context">The database context.</param>
    public OutboxRepository(OutboxDbContext context)
        : this(context, NullLogger<OutboxRepository>.Instance)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="OutboxRepository"/> class.
    /// </summary>
    /// <param name="context">The database context.</param>
    /// <param name="logger">The logger.</param>
    public OutboxRepository(OutboxDbContext context, ILogger<OutboxRepository> logger)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Adds a new outbox message to the database
    /// </summary>
    public async Task<OutboxMessage> AddAsync(OutboxMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        try
        {
            message.Validate();
            _context.OutboxMessages.Add(message);
            await _context.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Added outbox message {MessageId}", message.Id);
            return message;
        }
        catch (DbUpdateException ex)
        {
            // Stop tracking the failed insert so a later SaveChanges on this context does not retry it.
            _context.Entry(message).State = EntityState.Detached;
            throw new OutboxRepositoryException("Failed to add outbox message", nameof(AddAsync), ex);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidMessageException("Message validation failed", ex);
        }
    }

    /// <summary>
    /// Retrieves a message by its ID
    /// </summary>
    public async Task<OutboxMessage?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        try
        {
            var message = await _context.OutboxMessages.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
            LogRead(nameof(GetByIdAsync), message is null ? 0 : 1);
            if (message is null)
            {
                _logger.LogWarning("Outbox message {MessageId} was not found", id);
            }

            return message;
        }
        catch (Exception ex)
        {
            throw new OutboxRepositoryException("Failed to retrieve message by ID", nameof(GetByIdAsync), ex);
        }
    }

    /// <summary>
    /// Retrieves a message by its idempotency key for deduplication
    /// </summary>
    public async Task<OutboxMessage?> GetByIdempotencyKeyAsync(string idempotencyKey, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(idempotencyKey);

        try
        {
            var message = await _context.OutboxMessages.AsNoTracking()
                .FirstOrDefaultAsync(x => x.IdempotencyKey == idempotencyKey, cancellationToken);
            LogRead(nameof(GetByIdempotencyKeyAsync), message is null ? 0 : 1);
            if (message is null)
            {
                _logger.LogDebug("Outbox message with idempotency key {IdempotencyKey} was not found", idempotencyKey);
            }

            return message;
        }
        catch (Exception ex)
        {
            throw new OutboxRepositoryException("Failed to retrieve message by idempotency key", nameof(GetByIdempotencyKeyAsync), ex);
        }
    }

    /// <summary>
    /// Retrieves pending messages that should be published, ordered by priority and creation time
    /// </summary>
    public async Task<List<OutboxMessage>> GetPendingMessagesAsync(int batchSize, CancellationToken cancellationToken = default)
    {
        try
        {
            var messages = await _context.OutboxMessages.AsNoTracking()
                .Where(x => x.State == OutboxMessageState.Pending && !x.IsLocked)
                .Where(x => !x.ScheduledFor.HasValue || x.ScheduledFor <= DateTime.UtcNow)
                .OrderByDescending(x => x.Priority)
                .ThenBy(x => x.CreatedAt)
                .Take(batchSize)
                .ToListAsync(cancellationToken);
            LogRead(nameof(GetPendingMessagesAsync), messages.Count);
            return messages;
        }
        catch (Exception ex)
        {
            throw new OutboxRepositoryException("Failed to retrieve pending messages", nameof(GetPendingMessagesAsync), ex);
        }
    }

    /// <summary>
    /// Retrieves pending messages for a specific partition to maintain ordering
    /// </summary>
    public async Task<List<OutboxMessage>> GetPendingByPartitionAsync(string partitionKey, int batchSize, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(partitionKey);

        try
        {
            var messages = await _context.OutboxMessages.AsNoTracking()
                .Where(x => x.PartitionKey == partitionKey)
                .Where(x => x.State == OutboxMessageState.Pending && !x.IsLocked)
                .Where(x => !x.ScheduledFor.HasValue || x.ScheduledFor <= DateTime.UtcNow)
                .OrderBy(x => x.CreatedAt)
                .Take(batchSize)
                .ToListAsync(cancellationToken);
            LogRead(nameof(GetPendingByPartitionAsync), messages.Count);
            return messages;
        }
        catch (Exception ex)
        {
            throw new OutboxRepositoryException("Failed to retrieve pending messages by partition", nameof(GetPendingByPartitionAsync), ex);
        }
    }

    /// <summary>
    /// Retrieves messages scheduled for future delivery
    /// </summary>
    public async Task<List<OutboxMessage>> GetScheduledMessagesAsync(int batchSize, CancellationToken cancellationToken = default)
    {
        try
        {
            var now = DateTime.UtcNow;
            var messages = await _context.OutboxMessages.AsNoTracking()
                .Where(x => x.ScheduledFor.HasValue && x.ScheduledFor <= now)
                .Where(x => x.State == OutboxMessageState.Pending && !x.IsLocked)
                .OrderBy(x => x.ScheduledFor)
                .Take(batchSize)
                .ToListAsync(cancellationToken);
            LogRead(nameof(GetScheduledMessagesAsync), messages.Count);
            return messages;
        }
        catch (Exception ex)
        {
            throw new OutboxRepositoryException("Failed to retrieve scheduled messages", nameof(GetScheduledMessagesAsync), ex);
        }
    }

    /// <summary>
    /// Retrieves messages with expired processing locks for recovery
    /// </summary>
    public async Task<List<OutboxMessage>> GetExpiredLocksAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var now = DateTime.UtcNow;
            var messages = await _context.OutboxMessages.AsNoTracking()
                .Where(x => x.IsLocked && x.LockExpiresAt.HasValue && x.LockExpiresAt <= now)
                .OrderBy(x => x.LockExpiresAt)
                .ToListAsync(cancellationToken);
            LogRead(nameof(GetExpiredLocksAsync), messages.Count);
            return messages;
        }
        catch (Exception ex)
        {
            throw new OutboxRepositoryException("Failed to retrieve expired locks", nameof(GetExpiredLocksAsync), ex);
        }
    }

    /// <summary>
    /// Updates an existing outbox message
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="message"/> is null.</exception>
    /// <exception cref="OutboxRepositoryException">The update could not be persisted.</exception>
    public async Task UpdateAsync(OutboxMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        try
        {
            // Reads go through AsNoTracking, but the same scope may still track another
            // instance with this key (for example the one that was just added). Attaching
            // a second instance of the same key throws, so detach the stale one first.
            var tracked = _context.OutboxMessages.Local.FirstOrDefault(x => x.Id == message.Id);
            if (tracked is not null && !ReferenceEquals(tracked, message))
            {
                _context.Entry(tracked).State = EntityState.Detached;
            }

            _context.OutboxMessages.Update(message);
            await _context.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Updated outbox message {MessageId}", message.Id);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new OutboxRepositoryException("Concurrency conflict while updating message", nameof(UpdateAsync), ex);
        }
        catch (DbUpdateException ex)
        {
            throw new OutboxRepositoryException("Failed to update outbox message", nameof(UpdateAsync), ex);
        }
    }

    /// <summary>
    /// Deletes an outbox message
    /// </summary>
    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        try
        {
            var message = await _context.OutboxMessages.FindAsync(new object[] { id }, cancellationToken);
            var count = 0;
            if (message is not null)
            {
                _context.OutboxMessages.Remove(message);
                await _context.SaveChangesAsync(cancellationToken);
                count = 1;
            }

            _logger.LogInformation("Deleted {Count} outbox messages for {MessageId}", count, id);
        }
        catch (Exception ex)
        {
            throw new OutboxRepositoryException("Failed to delete outbox message", nameof(DeleteAsync), ex);
        }
    }

    /// <summary>
    /// Gets the count of pending messages
    /// </summary>
    public async Task<int> GetPendingCountAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var count = await _context.OutboxMessages.AsNoTracking()
                .CountAsync(x => x.State == OutboxMessageState.Pending, cancellationToken);
            LogRead(nameof(GetPendingCountAsync), count);
            return count;
        }
        catch (Exception ex)
        {
            throw new OutboxRepositoryException("Failed to get pending count", nameof(GetPendingCountAsync), ex);
        }
    }

    /// <summary>
    /// Gets the count of published messages
    /// </summary>
    public async Task<int> GetPublishedCountAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var count = await _context.OutboxMessages.AsNoTracking()
                .CountAsync(x => x.State == OutboxMessageState.Published, cancellationToken);
            LogRead(nameof(GetPublishedCountAsync), count);
            return count;
        }
        catch (Exception ex)
        {
            throw new OutboxRepositoryException("Failed to get published count", nameof(GetPublishedCountAsync), ex);
        }
    }

    /// <summary>
    /// Gets the count of failed messages
    /// </summary>
    public async Task<int> GetFailedCountAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var count = await _context.OutboxMessages.AsNoTracking()
                .CountAsync(x => x.State == OutboxMessageState.Failed, cancellationToken);
            LogRead(nameof(GetFailedCountAsync), count);
            return count;
        }
        catch (Exception ex)
        {
            throw new OutboxRepositoryException("Failed to get failed count", nameof(GetFailedCountAsync), ex);
        }
    }

    /// <summary>
    /// Gets comprehensive statistics about the outbox
    /// </summary>
    public async Task<OutboxStatistics> GetStatisticsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var messages = await _context.OutboxMessages.AsNoTracking().ToListAsync(cancellationToken);
            var dlCount = await _context.DeadLetters.AsNoTracking().CountAsync(cancellationToken);

            var oldestPending = messages
                .Where(x => x.State == OutboxMessageState.Pending)
                .OrderBy(x => x.CreatedAt)
                .FirstOrDefault();

            var publishedMessages = messages.Where(x => x.PublishedAt.HasValue).ToList();
            var avgPublishTime = publishedMessages.Any()
                ? publishedMessages.Average(x => (x.PublishedAt!.Value - x.CreatedAt).TotalSeconds)
                : 0;

            var statistics = new OutboxStatistics
            {
                TotalMessages = messages.Count,
                PendingMessages = messages.Count(x => x.State == OutboxMessageState.Pending),
                ProcessingMessages = messages.Count(x => x.State == OutboxMessageState.Processing),
                PublishedMessages = messages.Count(x => x.State == OutboxMessageState.Published),
                FailedMessages = messages.Count(x => x.State == OutboxMessageState.Failed),
                ArchivedMessages = messages.Count(x => x.State == OutboxMessageState.Archived),
                DeadLetterCount = dlCount,
                AveragePublishTime = TimeSpan.FromSeconds(avgPublishTime),
                OldestPendingAge = oldestPending is not null ? DateTime.UtcNow - oldestPending.CreatedAt : null
            };
            LogRead(nameof(GetStatisticsAsync), statistics.TotalMessages);
            return statistics;
        }
        catch (Exception ex)
        {
            throw new OutboxRepositoryException("Failed to get statistics", nameof(GetStatisticsAsync), ex);
        }
    }

    /// <summary>
    /// Retrieves all messages for a specific aggregate
    /// </summary>
    public async Task<List<OutboxMessage>> GetByAggregateIdAsync(string aggregateId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(aggregateId);

        try
        {
            var messages = await _context.OutboxMessages.AsNoTracking()
                .Where(x => x.AggregateId == aggregateId)
                .OrderBy(x => x.CreatedAt)
                .ToListAsync(cancellationToken);
            LogRead(nameof(GetByAggregateIdAsync), messages.Count);
            return messages;
        }
        catch (Exception ex)
        {
            throw new OutboxRepositoryException("Failed to retrieve messages by aggregate ID", nameof(GetByAggregateIdAsync), ex);
        }
    }

    /// <summary>
    /// Retrieves all messages for a specific topic
    /// </summary>
    public async Task<List<OutboxMessage>> GetByTopicAsync(string topic, int limit = 1000, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(topic);

        try
        {
            var messages = await _context.OutboxMessages.AsNoTracking()
                .Where(x => x.Topic == topic)
                .OrderByDescending(x => x.CreatedAt)
                .Take(limit)
                .ToListAsync(cancellationToken);
            LogRead(nameof(GetByTopicAsync), messages.Count);
            return messages;
        }
        catch (Exception ex)
        {
            throw new OutboxRepositoryException("Failed to retrieve messages by topic", nameof(GetByTopicAsync), ex);
        }
    }

    /// <summary>
    /// Retrieves all messages with a specific correlation ID
    /// </summary>
    public async Task<List<OutboxMessage>> GetByCorrelationIdAsync(string correlationId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(correlationId);

        try
        {
            var messages = await _context.OutboxMessages.AsNoTracking()
                .Where(x => x.CorrelationId == correlationId)
                .OrderBy(x => x.CreatedAt)
                .ToListAsync(cancellationToken);
            LogRead(nameof(GetByCorrelationIdAsync), messages.Count);
            return messages;
        }
        catch (Exception ex)
        {
            throw new OutboxRepositoryException("Failed to retrieve messages by correlation ID", nameof(GetByCorrelationIdAsync), ex);
        }
    }

    /// <summary>
    /// Retrieves all messages with a specific processing state
    /// </summary>
    public async Task<List<OutboxMessage>> GetByStateAsync(OutboxMessageState state, CancellationToken cancellationToken = default)
    {
        // Note: OutboxMessageState is an enum, not a reference type, so no null check needed
        try
        {
            var messages = await _context.OutboxMessages.AsNoTracking()
                .Where(x => x.State == state)
                .OrderBy(x => x.CreatedAt)
                .ToListAsync(cancellationToken);
            LogRead(nameof(GetByStateAsync), messages.Count);
            return messages;
        }
        catch (Exception ex)
        {
            throw new OutboxRepositoryException("Failed to retrieve messages by state", nameof(GetByStateAsync), ex);
        }
    }

    /// <summary>
    /// Retrieves all messages created within the specified date range
    /// </summary>
    public async Task<List<OutboxMessage>> GetByDateRangeAsync(DateTime startDate, DateTime endDate, CancellationToken cancellationToken = default)
    {
        try
        {
            var messages = await _context.OutboxMessages.AsNoTracking()
                .Where(x => x.CreatedAt >= startDate && x.CreatedAt <= endDate)
                .OrderBy(x => x.CreatedAt)
                .ToListAsync(cancellationToken);
            LogRead(nameof(GetByDateRangeAsync), messages.Count);
            return messages;
        }
        catch (Exception ex)
        {
            throw new OutboxRepositoryException("Failed to retrieve messages by date range", nameof(GetByDateRangeAsync), ex);
        }
    }

    /// <summary>
    /// Archives old published messages
    /// </summary>
    public async Task ArchiveOldMessagesAsync(DateTime olderThan, CancellationToken cancellationToken = default)
    {
        try
        {
            var messages = await _context.OutboxMessages
                .Where(x => x.State == OutboxMessageState.Published && x.PublishedAt < olderThan)
                .ToListAsync(cancellationToken);

            foreach (var msg in messages)
            {
                msg.State = OutboxMessageState.Archived;
            }

            await _context.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Archived {Count} outbox messages", messages.Count);
        }
        catch (Exception ex)
        {
            throw new OutboxRepositoryException("Failed to archive old messages", nameof(ArchiveOldMessagesAsync), ex);
        }
    }

    /// <summary>
    /// Deletes archived messages older than specified date
    /// </summary>
    public async Task<int> DeleteArchivedMessagesAsync(DateTime olderThan, CancellationToken cancellationToken = default)
    {
        try
        {
            var count = await _context.OutboxMessages
                .Where(x => x.State == OutboxMessageState.Archived && x.PublishedAt < olderThan)
                .ExecuteDeleteAsync(cancellationToken);

            _logger.LogInformation("Deleted {Count} archived outbox messages", count);
            return (int)count;
        }
        catch (Exception ex)
        {
            throw new OutboxRepositoryException("Failed to delete archived messages", nameof(DeleteArchivedMessagesAsync), ex);
        }
    }

    /// <summary>
    /// Retrieves all outbox messages with optional limit
    /// </summary>
    /// <param name="limit">Maximum number of messages to retrieve (default: 10000)</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>List of outbox messages</returns>
    public async Task<List<OutboxMessage>> GetAllAsync(int limit = DotnetOutboxPattern.Domain.OutboxConstants.MaxBatchSize, CancellationToken cancellationToken = default)
    {
        try
        {
            var messages = await _context.OutboxMessages.AsNoTracking()
                .OrderByDescending(x => x.CreatedAt)
                .Take(limit)
                .ToListAsync(cancellationToken);
            LogRead(nameof(GetAllAsync), messages.Count);
            return messages;
        }
        catch (Exception ex)
        {
            throw new OutboxRepositoryException("Failed to retrieve all messages", nameof(GetAllAsync), ex);
        }
    }

    /// <summary>
    /// Returns the creation timestamp of the oldest pending (unprocessed) message,
    /// or <c>null</c> if there are no pending messages.
    /// </summary>
    public async Task<DateTime?> GetOldestPendingMessageCreatedAtAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var createdAt = await _context.OutboxMessages.AsNoTracking()
                .Where(x => x.State == OutboxMessageState.Pending && !x.IsLocked)
                .OrderBy(x => x.CreatedAt)
                .Select(x => (DateTime?)x.CreatedAt)
                .FirstOrDefaultAsync(cancellationToken);
            LogRead(nameof(GetOldestPendingMessageCreatedAtAsync), createdAt.HasValue ? 1 : 0);
            return createdAt;
        }
        catch (Exception ex)
        {
            throw new OutboxRepositoryException(
                "Failed to retrieve oldest pending message timestamp",
                nameof(GetOldestPendingMessageCreatedAtAsync), ex);
        }
    }

    /// <summary>
    /// Claims a batch of pending messages with row-level locking for competing consumers
    /// Uses SQL Server's UPDLOCK/ROWLOCK/READPAST to atomically claim messages and prevent
    /// multiple instances from processing the same messages
    /// </summary>
    public async Task<List<OutboxMessage>> ClaimPendingMessagesBatchAsync(int batchSize, int lockDurationSeconds, CancellationToken cancellationToken = default)
    {
        try
        {
            var now = DateTime.UtcNow;

            var sql = $@"
WITH cte AS (
    SELECT TOP (@BatchSize) om.[{DatabaseSchema.Id}]
    FROM [{DatabaseSchema.OutboxMessages}] om WITH (UPDLOCK, ROWLOCK, READPAST)
    WHERE om.[{DatabaseSchema.State}] = @PendingState
        AND (om.[{DatabaseSchema.ScheduledFor}] IS NULL OR om.[{DatabaseSchema.ScheduledFor}] <= @Now)
        AND om.[{DatabaseSchema.IsLocked}] = 0
    ORDER BY om.[{DatabaseSchema.Priority}] DESC, om.[{DatabaseSchema.CreatedAt}] ASC
)
UPDATE om
SET
    om.[{DatabaseSchema.State}] = @ProcessingState,
    om.[{DatabaseSchema.IsLocked}] = 1,
    om.[{DatabaseSchema.LockExpiresAt}] = DATEADD(SECOND, @LockDurationSeconds, @Now),
    om.[{DatabaseSchema.LastProcessedAt}] = @Now
OUTPUT inserted.[{DatabaseSchema.Id}] AS [{DatabaseSchema.Id}]
FROM [{DatabaseSchema.OutboxMessages}] om
INNER JOIN cte ON om.[{DatabaseSchema.Id}] = cte.[{DatabaseSchema.Id}];
";

            var parameters = new[]
            {
                new Microsoft.Data.SqlClient.SqlParameter("@BatchSize", batchSize),
                new Microsoft.Data.SqlClient.SqlParameter("@Now", now),
                new Microsoft.Data.SqlClient.SqlParameter("@PendingState", (int)OutboxMessageState.Pending),
                new Microsoft.Data.SqlClient.SqlParameter("@ProcessingState", (int)OutboxMessageState.Processing),
                new Microsoft.Data.SqlClient.SqlParameter("@LockDurationSeconds", lockDurationSeconds),
            };

            var claimedMessageIds = await _context.Database
                .SqlQueryRaw<Guid>(sql, parameters)
                .ToListAsync(cancellationToken);

            return await LoadClaimedMessagesAsync(claimedMessageIds, cancellationToken);
        }
        catch (Exception ex)
        {
            throw new OutboxRepositoryException("Failed to claim pending messages batch", nameof(ClaimPendingMessagesBatchAsync), ex);
        }
    }

    /// <summary>
    /// Claims pending messages for a specific partition with row-level locking
    /// </summary>
    public async Task<List<OutboxMessage>> ClaimPendingMessagesByPartitionBatchAsync(string partitionKey, int batchSize, int lockDurationSeconds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(partitionKey);

        try
        {
            var now = DateTime.UtcNow;

            var sql = $@"
WITH cte AS (
    SELECT TOP (@BatchSize) om.[{DatabaseSchema.Id}]
    FROM [{DatabaseSchema.OutboxMessages}] om WITH (UPDLOCK, ROWLOCK, READPAST)
    WHERE om.[{DatabaseSchema.PartitionKey}] = @PartitionKey
        AND om.[{DatabaseSchema.State}] = @PendingState
        AND (om.[{DatabaseSchema.ScheduledFor}] IS NULL OR om.[{DatabaseSchema.ScheduledFor}] <= @Now)
        AND om.[{DatabaseSchema.IsLocked}] = 0
    ORDER BY om.[{DatabaseSchema.CreatedAt}] ASC
)
UPDATE om
SET
    om.[{DatabaseSchema.State}] = @ProcessingState,
    om.[{DatabaseSchema.IsLocked}] = 1,
    om.[{DatabaseSchema.LockExpiresAt}] = DATEADD(SECOND, @LockDurationSeconds, @Now),
    om.[{DatabaseSchema.LastProcessedAt}] = @Now
OUTPUT inserted.[{DatabaseSchema.Id}] AS [{DatabaseSchema.Id}]
FROM [{DatabaseSchema.OutboxMessages}] om
INNER JOIN cte ON om.[{DatabaseSchema.Id}] = cte.[{DatabaseSchema.Id}];
";

            var parameters = new[]
            {
                new Microsoft.Data.SqlClient.SqlParameter("@BatchSize", batchSize),
                new Microsoft.Data.SqlClient.SqlParameter("@Now", now),
                new Microsoft.Data.SqlClient.SqlParameter("@PendingState", (int)OutboxMessageState.Pending),
                new Microsoft.Data.SqlClient.SqlParameter("@ProcessingState", (int)OutboxMessageState.Processing),
                new Microsoft.Data.SqlClient.SqlParameter("@LockDurationSeconds", lockDurationSeconds),
                new Microsoft.Data.SqlClient.SqlParameter("@PartitionKey", partitionKey),
            };

            var claimedMessageIds = await _context.Database
                .SqlQueryRaw<Guid>(sql, parameters)
                .ToListAsync(cancellationToken);

            return await LoadClaimedMessagesAsync(claimedMessageIds, cancellationToken);
        }
        catch (Exception ex)
        {
            throw new OutboxRepositoryException("Failed to claim pending messages by partition batch", nameof(ClaimPendingMessagesByPartitionBatchAsync), ex);
        }
    }

    /// <summary>
    /// Claims scheduled messages that are due for processing with row-level locking
    /// </summary>
    public async Task<List<OutboxMessage>> ClaimScheduledMessagesBatchAsync(int batchSize, int lockDurationSeconds, CancellationToken cancellationToken = default)
    {
        try
        {
            var now = DateTime.UtcNow;

            var sql = $@"
WITH cte AS (
    SELECT TOP (@BatchSize) om.[{DatabaseSchema.Id}]
    FROM [{DatabaseSchema.OutboxMessages}] om WITH (UPDLOCK, ROWLOCK, READPAST)
    WHERE om.[{DatabaseSchema.State}] = @PendingState
        AND om.[{DatabaseSchema.ScheduledFor}] IS NOT NULL
        AND om.[{DatabaseSchema.ScheduledFor}] <= @Now
        AND om.[{DatabaseSchema.IsLocked}] = 0
    ORDER BY om.[{DatabaseSchema.ScheduledFor}] ASC
)
UPDATE om
SET
    om.[{DatabaseSchema.State}] = @ProcessingState,
    om.[{DatabaseSchema.IsLocked}] = 1,
    om.[{DatabaseSchema.LockExpiresAt}] = DATEADD(SECOND, @LockDurationSeconds, @Now),
    om.[{DatabaseSchema.LastProcessedAt}] = @Now
OUTPUT inserted.[{DatabaseSchema.Id}] AS [{DatabaseSchema.Id}]
FROM [{DatabaseSchema.OutboxMessages}] om
INNER JOIN cte ON om.[{DatabaseSchema.Id}] = cte.[{DatabaseSchema.Id}];
";

            var parameters = new[]
            {
                new Microsoft.Data.SqlClient.SqlParameter("@BatchSize", batchSize),
                new Microsoft.Data.SqlClient.SqlParameter("@Now", now),
                new Microsoft.Data.SqlClient.SqlParameter("@PendingState", (int)OutboxMessageState.Pending),
                new Microsoft.Data.SqlClient.SqlParameter("@ProcessingState", (int)OutboxMessageState.Processing),
                new Microsoft.Data.SqlClient.SqlParameter("@LockDurationSeconds", lockDurationSeconds),
            };

            var claimedMessageIds = await _context.Database
                .SqlQueryRaw<Guid>(sql, parameters)
                .ToListAsync(cancellationToken);

            return await LoadClaimedMessagesAsync(claimedMessageIds, cancellationToken);
        }
        catch (Exception ex)
        {
            throw new OutboxRepositoryException("Failed to claim scheduled messages batch", nameof(ClaimScheduledMessagesBatchAsync), ex);
        }
    }

    /// <summary>
    /// Loads the full message entities for the given claimed message IDs.
    /// </summary>
    private async Task<List<OutboxMessage>> LoadClaimedMessagesAsync(List<Guid> claimedMessageIds, CancellationToken cancellationToken)
    {
        if (claimedMessageIds.Count == 0)
        {
            return new List<OutboxMessage>();
        }

        return await _context.OutboxMessages
            .Where(m => claimedMessageIds.Contains(m.Id))
            .ToListAsync(cancellationToken);
    }

    private void LogRead(string queryName, long count)
    {
        _logger.LogDebug("Executed outbox query {QueryName} with {Count} results", queryName, count);
    }
}
