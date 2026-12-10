#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using Microsoft.EntityFrameworkCore;
using DotnetOutboxPattern.Domain;
using DotnetOutboxPattern.Dtos;
using DotnetOutboxPattern.Exceptions;

namespace DotnetOutboxPattern.Data;

/// <summary>
/// Repository interface for managing dead letter messages
/// </summary>
public interface IDeadLetterRepository
{
    /// <summary>
    /// Adds a new dead letter record to the database
    /// </summary>
    Task<DeadLetter> AddAsync(DeadLetter deadLetter, CancellationToken cancellationToken = default);
    /// <summary>
    /// Retrieves a dead letter by its ID
    /// </summary>
    Task<DeadLetter?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    /// <summary>
    /// Retrieves a dead letter by its associated outbox message ID
    /// </summary>
    Task<DeadLetter?> GetByOutboxMessageIdAsync(Guid outboxMessageId, CancellationToken cancellationToken = default);
    /// <summary>
    /// Retrieves unreviewed dead letters that require operator attention
    /// </summary>
    Task<List<DeadLetter>> GetUnreviewedAsync(int limit = 100, CancellationToken cancellationToken = default);
    /// <summary>
    /// Retrieves all dead letters with pagination
    /// </summary>
    Task<List<DeadLetter>> GetAllAsync(int skip = 0, int limit = 1000, CancellationToken cancellationToken = default);
    /// <summary>
    /// Retrieves dead letters for a specific topic
    /// </summary>
    Task<List<DeadLetter>> GetByTopicAsync(string topic, CancellationToken cancellationToken = default);
    /// <summary>
    /// Retrieves dead letters for a specific aggregate
    /// </summary>
    Task<List<DeadLetter>> GetByAggregateIdAsync(string aggregateId, CancellationToken cancellationToken = default);
    /// <summary>
    /// Updates an existing dead letter record
    /// </summary>
    Task UpdateAsync(DeadLetter deadLetter, CancellationToken cancellationToken = default);
    /// <summary>
    /// Deletes a dead letter record
    /// </summary>
    Task DeleteAsync(Guid id, CancellationToken cancellationToken = default);
    /// <summary>
    /// Gets the total count of dead letters
    /// </summary>
    Task<int> GetCountAsync(CancellationToken cancellationToken = default);
    /// <summary>
    /// Gets the count of unreviewed dead letters
    /// </summary>
    Task<int> GetUnreviewedCountAsync(CancellationToken cancellationToken = default);
    /// <summary>
    /// Gets the count of requeued dead letters
    /// </summary>
    Task<int> GetRequeuedCountAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists dead letters with optional filtering and pagination
    /// </summary>
    Task<PaginatedResponse<DeadLetterDto>> ListAsync(DeadLetterListFilter filter, int skip = 0, int limit = 100, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the count of dead letters matching the specified filter
    /// </summary>
    Task<int> GetCountByFilterAsync(DeadLetterListFilter filter, CancellationToken cancellationToken = default);

    /// <summary>
    /// Requeues a batch of dead letters back to the outbox for retry
    /// </summary>
    Task<DeadLetterBatchRequeueResult> BatchRequeueAsync(List<Guid> deadLetterIds, string reason, CancellationToken cancellationToken = default);

    /// <summary>
    /// Purges dead letters older than the configurable retention window
    /// </summary>
    Task<DeadLetterPurgeResult> PurgeOlderThanAsync(DeadLetterPurgeRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// Default implementation of IDeadLetterRepository using Entity Framework Core
/// </summary>
public sealed class DeadLetterRepository : IDeadLetterRepository
{
    private readonly OutboxDbContext _context;

    public DeadLetterRepository(OutboxDbContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
    }

    /// <summary>
    /// Adds a new dead letter record to the database.
    /// The store holds at most one dead letter per outbox message (unique index on
    /// <c>OutboxMessageId</c>), so a message that was requeued and has exhausted its retries again
    /// replaces its previous dead letter record.
    /// </summary>
    public async Task<DeadLetter> AddAsync(DeadLetter deadLetter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(deadLetter);

        try
        {
            var previous = await _context.DeadLetters
                .Where(x => x.OutboxMessageId == deadLetter.OutboxMessageId)
                .ToListAsync(cancellationToken);

            if (previous.Count > 0)
            {
                // Delete before inserting in a separate save, so the unique index never sees both rows.
                _context.DeadLetters.RemoveRange(previous);
                await _context.SaveChangesAsync(cancellationToken);
            }

            _context.DeadLetters.Add(deadLetter);
            await _context.SaveChangesAsync(cancellationToken);
            return deadLetter;
        }
        catch (DbUpdateException ex)
        {
            throw new DeadLetterException("Failed to add dead letter", deadLetter.OutboxMessageId, ex);
        }
    }

    /// <summary>
    /// Retrieves a dead letter by its ID
    /// </summary>
    public async Task<DeadLetter?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        try
        {
            return await _context.DeadLetters.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        }
        catch (Exception ex)
        {
            throw new DeadLetterException("Failed to retrieve dead letter by ID", Guid.Empty, ex);
        }
    }

    /// <summary>
    /// Retrieves a dead letter by its associated outbox message ID
    /// </summary>
    public async Task<DeadLetter?> GetByOutboxMessageIdAsync(Guid outboxMessageId, CancellationToken cancellationToken = default)
    {
        try
        {
            return await _context.DeadLetters.AsNoTracking()
                .FirstOrDefaultAsync(x => x.OutboxMessageId == outboxMessageId, cancellationToken);
        }
        catch (Exception ex)
        {
            throw new DeadLetterException("Failed to retrieve dead letter by outbox message ID", outboxMessageId, ex);
        }
    }

    /// <summary>
    /// Retrieves unreviewed dead letters that require operator attention
    /// </summary>
    public async Task<List<DeadLetter>> GetUnreviewedAsync(int limit = 100, CancellationToken cancellationToken = default)
    {
        try
        {
            return await _context.DeadLetters.AsNoTracking()
                .Where(x => !x.IsReviewed)
                .OrderBy(x => x.MovedToDlqAt)
                .Take(limit)
                .ToListAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            throw new DeadLetterException("Failed to retrieve unreviewed dead letters", Guid.Empty, ex);
        }
    }

    /// <summary>
    /// Retrieves all dead letters with pagination
    /// </summary>
    public async Task<List<DeadLetter>> GetAllAsync(int skip = 0, int limit = 1000, CancellationToken cancellationToken = default)
    {
        try
        {
            return await _context.DeadLetters.AsNoTracking()
                .OrderByDescending(x => x.MovedToDlqAt)
                .Skip(skip)
                .Take(limit)
                .ToListAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            throw new DeadLetterException("Failed to retrieve dead letters", Guid.Empty, ex);
        }
    }

    /// <summary>
    /// Retrieves dead letters for a specific topic
    /// </summary>
    public async Task<List<DeadLetter>> GetByTopicAsync(string topic, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(topic);

        try
        {
            return await _context.DeadLetters.AsNoTracking()
                .Where(x => x.Topic == topic)
                .OrderByDescending(x => x.MovedToDlqAt)
                .ToListAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            throw new DeadLetterException("Failed to retrieve dead letters by topic", Guid.Empty, ex);
        }
    }

    /// <summary>
    /// Retrieves dead letters for a specific aggregate
    /// </summary>
    public async Task<List<DeadLetter>> GetByAggregateIdAsync(string aggregateId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(aggregateId);

        try
        {
            return await _context.DeadLetters.AsNoTracking()
                .Where(x => x.AggregateId == aggregateId)
                .OrderBy(x => x.MovedToDlqAt)
                .ToListAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            throw new DeadLetterException("Failed to retrieve dead letters by aggregate ID", Guid.Empty, ex);
        }
    }

    /// <summary>
    /// Updates an existing dead letter record
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="deadLetter"/> is null.</exception>
    public async Task UpdateAsync(DeadLetter deadLetter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(deadLetter);

        try
        {
            // Another instance with the same key may already be tracked in this scope
            // (for example the one that was just added); attaching a second one throws.
            var tracked = _context.DeadLetters.Local.FirstOrDefault(x => x.Id == deadLetter.Id);
            if (tracked is not null && !ReferenceEquals(tracked, deadLetter))
            {
                _context.Entry(tracked).State = EntityState.Detached;
            }

            _context.DeadLetters.Update(deadLetter);
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new DeadLetterException("Concurrency conflict while updating dead letter", deadLetter.OutboxMessageId, ex);
        }
        catch (DbUpdateException ex)
        {
            throw new DeadLetterException("Failed to update dead letter", deadLetter.OutboxMessageId, ex);
        }
    }

    /// <summary>
    /// Deletes a dead letter record
    /// </summary>
    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        try
        {
            var deadLetter = await _context.DeadLetters.FindAsync(new object[] { id }, cancellationToken);
            if (deadLetter is not null)
            {
                _context.DeadLetters.Remove(deadLetter);
                await _context.SaveChangesAsync(cancellationToken);
            }
        }
        catch (Exception ex)
        {
            throw new DeadLetterException("Failed to delete dead letter", Guid.Empty, ex);
        }
    }

    /// <summary>
    /// Gets the total count of dead letters
    /// </summary>
    public async Task<int> GetCountAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await _context.DeadLetters.AsNoTracking().CountAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            throw new DeadLetterException("Failed to get dead letter count", Guid.Empty, ex);
        }
    }

    /// <summary>
    /// Gets the count of unreviewed dead letters
    /// </summary>
    public async Task<int> GetUnreviewedCountAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await _context.DeadLetters.AsNoTracking()
                .CountAsync(x => !x.IsReviewed, cancellationToken);
        }
        catch (Exception ex)
        {
            throw new DeadLetterException("Failed to get unreviewed dead letter count", Guid.Empty, ex);
        }
    }

    /// <summary>
    /// Gets the count of requeued dead letters
    /// </summary>
    public async Task<int> GetRequeuedCountAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await _context.DeadLetters.AsNoTracking()
                .CountAsync(x => x.IsRequeued, cancellationToken);
        }
        catch (Exception ex)
        {
            throw new DeadLetterException("Failed to get requeued dead letter count", Guid.Empty, ex);
        }
    }

    /// <summary>
    /// Lists dead letters with optional filtering and pagination
    /// </summary>
    public async Task<PaginatedResponse<DeadLetterDto>> ListAsync(DeadLetterListFilter filter, int skip = 0, int limit = 100, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        try
        {
            var query = _context.DeadLetters.AsNoTracking().AsQueryable();

            if (!string.IsNullOrWhiteSpace(filter.Topic))
            {
                query = query.Where(x => x.Topic == filter.Topic);
            }

            if (!string.IsNullOrWhiteSpace(filter.EventTypeName))
            {
                query = query.Where(x => x.EventTypeName == filter.EventTypeName);
            }

            if (!string.IsNullOrWhiteSpace(filter.FailureReason))
            {
                query = query.Where(x => x.ErrorMessage.Contains(filter.FailureReason) ||
                                         (x.FailureReason != null && x.FailureReason.Contains(filter.FailureReason)));
            }

            if (filter.MinAgeDays.HasValue)
            {
                var minDate = DateTime.UtcNow.AddDays(-filter.MinAgeDays.Value);
                query = query.Where(x => x.MovedToDlqAt <= minDate);
            }

            if (filter.MaxAgeDays.HasValue)
            {
                var maxDate = DateTime.UtcNow.AddDays(-filter.MaxAgeDays.Value);
                query = query.Where(x => x.MovedToDlqAt >= maxDate);
            }

            var totalCount = await query.CountAsync(cancellationToken);

            var items = await query
                .OrderByDescending(x => x.MovedToDlqAt)
                .Skip(skip)
                .Take(limit)
                .Select(x => new DeadLetterDto(x))
                .ToListAsync(cancellationToken);

            return new PaginatedResponse<DeadLetterDto>
            {
                Page = (skip / limit) + 1,
                PageSize = limit,
                Items = items,
                TotalItems = totalCount
            };
        }
        catch (Exception ex)
        {
            throw new DeadLetterException("Failed to list dead letters", Guid.Empty, ex);
        }
    }

    /// <summary>
    /// Gets the count of dead letters matching the specified filter
    /// </summary>
    public async Task<int> GetCountByFilterAsync(DeadLetterListFilter filter, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);

        try
        {
            var query = _context.DeadLetters.AsNoTracking().AsQueryable();

            if (!string.IsNullOrWhiteSpace(filter.Topic))
            {
                query = query.Where(x => x.Topic == filter.Topic);
            }

            if (!string.IsNullOrWhiteSpace(filter.EventTypeName))
            {
                query = query.Where(x => x.EventTypeName == filter.EventTypeName);
            }

            if (!string.IsNullOrWhiteSpace(filter.FailureReason))
            {
                query = query.Where(x => x.ErrorMessage.Contains(filter.FailureReason) ||
                                         (x.FailureReason != null && x.FailureReason.Contains(filter.FailureReason)));
            }

            if (filter.MinAgeDays.HasValue)
            {
                var minDate = DateTime.UtcNow.AddDays(-filter.MinAgeDays.Value);
                query = query.Where(x => x.MovedToDlqAt <= minDate);
            }

            if (filter.MaxAgeDays.HasValue)
            {
                var maxDate = DateTime.UtcNow.AddDays(-filter.MaxAgeDays.Value);
                query = query.Where(x => x.MovedToDlqAt >= maxDate);
            }

            return await query.CountAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            throw new DeadLetterException("Failed to get dead letter count by filter", Guid.Empty, ex);
        }
    }

    /// <summary>
    /// Requeues a batch of dead letters back to the outbox for retry
    /// </summary>
    public async Task<DeadLetterBatchRequeueResult> BatchRequeueAsync(List<Guid> deadLetterIds, string reason, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(deadLetterIds);
        ArgumentNullException.ThrowIfNull(reason);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        var result = new DeadLetterBatchRequeueResult();

        try
        {
            var deadLetters = await _context.DeadLetters
                .Where(x => deadLetterIds.Contains(x.Id))
                .ToListAsync(cancellationToken);

            foreach (var deadLetter in deadLetters)
            {
                try
                {
                    deadLetter.MarkAsRequeued(reason);
                    _context.DeadLetters.Update(deadLetter);
                    result.RequeuedCount++;
                }
                catch (Exception ex)
                {
                    result.FailedCount++;
                    result.Failures.Add(new DeadLetterRequeueFailure
                    {
                        DeadLetterId = deadLetter.Id,
                        ErrorMessage = ex.Message
                    });
                }
            }

            await _context.SaveChangesAsync(cancellationToken);
            result.CompletedAt = DateTime.UtcNow;

            return result;
        }
        catch (Exception ex)
        {
            throw new DeadLetterException("Failed to batch requeue dead letters", Guid.Empty, ex);
        }
    }

    /// <summary>
    /// Purges dead letters older than the configurable retention window
    /// </summary>
    public async Task<DeadLetterPurgeResult> PurgeOlderThanAsync(DeadLetterPurgeRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.MinAgeDays);

        try
        {
            var cutoffDate = DateTime.UtcNow.AddDays(-request.MinAgeDays);

            var query = _context.DeadLetters.Where(x => x.MovedToDlqAt <= cutoffDate);

            if (request.MaxAgeDays.HasValue && request.MaxAgeDays.Value > 0)
            {
                var maxDate = DateTime.UtcNow.AddDays(-request.MaxAgeDays.Value);
                query = query.Where(x => x.MovedToDlqAt >= maxDate);
            }

            if (!request.IncludeRequeued)
            {
                query = query.Where(x => !x.IsRequeued);
            }

            var toDelete = await query.ToListAsync(cancellationToken);

            if (toDelete.Count > 0)
            {
                _context.DeadLetters.RemoveRange(toDelete);
                await _context.SaveChangesAsync(cancellationToken);
            }

            return new DeadLetterPurgeResult
            {
                PurgedCount = toDelete.Count,
                CompletedAt = DateTime.UtcNow
            };
        }
        catch (Exception ex)
        {
            throw new DeadLetterException("Failed to purge old dead letters", Guid.Empty, ex);
        }
    }
}
