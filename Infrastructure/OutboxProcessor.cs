#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using DotnetOutboxPattern.Configuration;
using DotnetOutboxPattern.Data;
using DotnetOutboxPattern.Domain;
using System.Diagnostics;
using DotnetOutboxPattern.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DotnetOutboxPattern.Infrastructure;

/// <summary>
/// Configuration options for the outbox processor background service
/// </summary>
public sealed class OutboxProcessorOptions : IOutboxProcessorOptions
{
    /// <summary>
    /// Whether to enable the background processor
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Batch size for processing messages
    /// </summary>
    public int BatchSize { get; set; } = 100;

    /// <summary>
    /// Delay between processing batches (milliseconds)
    /// </summary>
    public int DelayBetweenBatches { get; set; } = 5000;

    /// <summary>
    /// How often to check for expired locks (milliseconds)
    /// </summary>
    public int CheckExpiredLocksInterval { get; set; } = 60000;

    /// <summary>
    /// Lock duration for processing (seconds)
    /// </summary>
    public int LockDurationSeconds { get; set; } = 300;

        /// <summary>
    /// Whether to use batch claiming with row-level locking for competing consumers
    /// When enabled, messages are claimed in batches using SQL Server's UPDLOCK/ROWLOCK/READPAST
    /// to prevent multiple instances from processing the same messages
    /// </summary>
    public bool UseBatchClaiming { get; set; } = true;

    /// <summary>
    /// Maximum number of messages to claim in a single batch when UseBatchClaiming is enabled
    /// </summary>
    public int MaxBatchClaimSize { get; set; } = 100;

    /// <summary>
    /// Whether to process partitioned messages sequentially
    /// </summary>
    public bool PreservePartitionOrdering { get; set; } = true;

    /// <summary>
    /// Age threshold (in minutes) beyond which an unprocessed message triggers a warning log.
    /// Default is 5 minutes.
    /// </summary>
    public int OldestMessageAgeThresholdMinutes { get; set; } = 5;

    /// <summary>
    /// Strategy used to grow the delay between batches when consecutive batches find no work.
    /// Defaults to <see cref="BackoffStrategy.None"/>, which keeps the fixed
    /// <see cref="DelayBetweenBatches"/> the service has always used.
    /// </summary>
    public BackoffStrategy BackoffStrategy { get; set; } = BackoffStrategy.None;

    /// <summary>
    /// Multiplier applied per empty batch when <see cref="BackoffStrategy"/> is
    /// <see cref="BackoffStrategy.Exponential"/>. Must be greater than or equal to 1.
    /// </summary>
    public double BackoffMultiplier { get; set; } = 2.0;

    /// <summary>
    /// Upper bound (milliseconds) on the delay produced by backoff, so an idle processor never
    /// waits longer than this between polls. Must be greater than or equal to
    /// <see cref="DelayBetweenBatches"/>.
    /// </summary>
    public int MaxDelayBetweenBatches { get; set; } = 60000;
}

/// <summary>
/// Strategy for scaling the poll delay when the outbox is idle. Backing off while there is no
/// work reduces needless database round-trips; the delay resets to the base value as soon as a
/// batch does work.
/// </summary>
public enum BackoffStrategy
{
    /// <summary>Always wait the fixed <see cref="OutboxProcessorOptions.DelayBetweenBatches"/>.</summary>
    None = 0,

    /// <summary>Wait a constant delay (identical to <see cref="None"/>, named for intent).</summary>
    Fixed = 1,

    /// <summary>Multiply the delay by <see cref="OutboxProcessorOptions.BackoffMultiplier"/> per empty batch, capped at the max.</summary>
    Exponential = 2
}

/// <summary>
/// Background service for processing outbox messages
/// Continuously polls for pending messages and publishes them
/// </summary>
public sealed partial class OutboxProcessor : BackgroundService
{
    /// <summary>
    /// Delay (milliseconds) before retrying after an error, so a downed downstream
    /// service is not hammered immediately.
    /// </summary>
    private const int RetryDelayMilliseconds = 10000;

    private readonly IServiceProvider _serviceProvider;
    private readonly IOutboxProcessorOptions _options;
    private readonly ILogger<OutboxProcessor> _logger;
    private readonly HealthMetrics _health;
    private readonly CircuitBreaker _circuitBreaker;
    private DateTime _lastExpiredLockCheck = DateTime.UtcNow;
    private int _consecutiveEmptyBatches;

    /// <summary>
    /// Initializes a new instance of the <see cref="OutboxProcessor"/> class.
    /// </summary>
    /// <param name="serviceProvider">The service provider for resolving dependencies.</param>
    /// <param name="options">The configuration options for the outbox processor.</param>
    /// <param name="logger">
    /// The logger for logging events. Defaults to <see cref="NullLogger{T}"/> when omitted,
    /// so existing callers that do not supply a logger keep working.
    /// </param>
    public OutboxProcessor(
        IServiceProvider serviceProvider,
        IOutboxProcessorOptions options,
        ILogger<OutboxProcessor>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(serviceProvider);
        ArgumentNullException.ThrowIfNull(options);
        _serviceProvider = serviceProvider;
        _options = options;
        _logger = logger ?? NullLogger<OutboxProcessor>.Instance;
        _health = new HealthMetrics();
        _circuitBreaker = new CircuitBreaker(new CircuitBreakerOptions(), _logger);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("Outbox processor is disabled");
            return;
        }

        LogProcessorStarted(_options.BatchSize, _options.DelayBetweenBatches);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Update circuit breaker state in health metrics
                _health.CircuitState = (Domain.CircuitState)_circuitBreaker.State;

                // When circuit is open, sleep until it's ready to try again
                // This prevents hammering a downed downstream service
                if (!_circuitBreaker.IsAllowed)
                {
                    _logger.LogDebug("Circuit breaker is open, sleeping to allow recovery");
                    await Task.Delay(_options.DelayBetweenBatches, stoppingToken);
                    continue;
                }

                // Check for and release expired locks
                if (DateTime.UtcNow - _lastExpiredLockCheck > TimeSpan.FromMilliseconds(_options.CheckExpiredLocksInterval))
                {
                    await ReleaseExpiredLocksAsync(stoppingToken);
                    _lastExpiredLockCheck = DateTime.UtcNow;
                }

                // Warn if messages are stuck / growing too old
                await CheckOldestMessageAgeAsync(stoppingToken);

                var batchTimer = Stopwatch.StartNew();
                LogBatchStarted(_options.BatchSize);

                // Process pending messages
                var (pendingProcessed, pendingFailed) = await ProcessPendingMessagesAsync(stoppingToken);

                // Process scheduled messages
                var (scheduledProcessed, scheduledFailed) = await ProcessScheduledMessagesAsync(stoppingToken);

                var batchProcessed = pendingProcessed + scheduledProcessed;
                var batchFailed = pendingFailed + scheduledFailed;
                LogBatchFinished(batchProcessed, batchFailed, batchTimer.Elapsed.TotalMilliseconds);

                var pendingWorked = pendingProcessed + pendingFailed > 0;
                var scheduledWorked = scheduledProcessed + scheduledFailed > 0;

                // Track idle streak so an idle processor can back off its polling and stop
                // hammering the database when there is nothing to publish.
                if (pendingWorked || scheduledWorked)
                {
                    _consecutiveEmptyBatches = 0;
                    _circuitBreaker.RecordSuccess();
                }
                else if (_consecutiveEmptyBatches < int.MaxValue)
                {
                    _consecutiveEmptyBatches++;
                }

                // Wait before next batch (honouring the configured backoff strategy when the
                // concrete options type exposes one; otherwise the fixed delay is used).
                await Task.Delay(NextDelay(), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                _logger.LogInformation("Outbox processor cancelled");
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in outbox processor");
                _health.IsHealthy = false;
                _health.ErrorMessage = ex.Message;
                _health.ConsecutiveFailures++;
                _circuitBreaker.RecordFailure(ex);

                // Wait a bit longer before retrying after an error
                await Task.Delay(RetryDelayMilliseconds, stoppingToken);
            }
        }

        LogProcessorStopped();
    }

    /// <summary>
    /// Resolves the delay before the next poll. When the injected options are the concrete
    /// <see cref="OutboxProcessorOptions"/>, the configured backoff strategy is applied via
    /// <see cref="OutboxBackoffExtensions.ComputeDelay"/>; otherwise the interface's fixed
    /// <see cref="IOutboxProcessorOptions.DelayBetweenBatches"/> is used unchanged.
    /// </summary>
    private TimeSpan NextDelay()
    {
        if (_options is OutboxProcessorOptions concrete)
        {
            return concrete.ComputeDelay(_consecutiveEmptyBatches);
        }

        return TimeSpan.FromMilliseconds(_options.DelayBetweenBatches);
    }

    /// <summary>
    /// Processes pending outbox messages and reports how many were published and how many failed,
    /// so the caller can log batch totals and reset its idle-backoff streak.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token indicating when the operation should be cancelled.</param>
    /// <returns>The number of messages published and the number that failed in this pass.</returns>
    private async Task<(int Processed, int Failed)> ProcessPendingMessagesAsync(CancellationToken cancellationToken)
    {
        // Check circuit breaker before attempting to publish
        if (!_circuitBreaker.IsAllowed)
        {
            _logger.LogDebug("Skipping message processing - circuit breaker is open");
            return (0, 0);
        }

        using var scope = _serviceProvider.CreateScope();
        var publishingService = scope.ServiceProvider.GetRequiredService<IMessagePublishingService>();

        var result = await publishingService.ProcessPendingMessagesAsync(_options.BatchSize, cancellationToken);

        if (result.ProcessedCount > 0)
        {
            _logger.LogInformation(
                "Processed {Processed} messages, {Failed} failed",
                result.ProcessedCount, result.FailedCount);

            if (result.Success)
            {
                _health.IsHealthy = true;
                _health.ConsecutiveFailures = 0;
            }
            else
            {
                _health.IsHealthy = false;
            }
            _health.LastSuccessfulPublish = DateTime.UtcNow;
        }
        else if (result.FailedCount > 0)
        {
            _health.IsHealthy = false;
        }

        return (result.ProcessedCount, result.FailedCount);
    }

    /// <summary>
    /// Processes messages scheduled for future delivery and reports how many were published and
    /// how many failed, so the caller can log batch totals and reset its idle-backoff streak.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token indicating when the operation should be cancelled.</param>
    /// <returns>The number of messages published and the number that failed in this pass.</returns>
    private async Task<(int Processed, int Failed)> ProcessScheduledMessagesAsync(CancellationToken cancellationToken)
    {
        // Check circuit breaker before attempting to publish
        if (!_circuitBreaker.IsAllowed)
        {
            _logger.LogDebug("Skipping scheduled message processing - circuit breaker is open");
            return (0, 0);
        }

        using var scope = _serviceProvider.CreateScope();
        var publishingService = scope.ServiceProvider.GetRequiredService<IMessagePublishingService>();

        var result = await publishingService.ProcessScheduledMessagesAsync(_options.BatchSize, cancellationToken);

        if (result.ProcessedCount > 0)
        {
            _logger.LogInformation(
                "Processed {Processed} scheduled messages, {Failed} failed",
                result.ProcessedCount, result.FailedCount);
        }

        return (result.ProcessedCount, result.FailedCount);
    }

    /// <summary>
    /// Releases locks on messages that have expired
    /// Allows them to be retried by other processors
    /// </summary>
    /// <param name="cancellationToken">The cancellation token indicating when the operation should be cancelled.</param>
    private async Task ReleaseExpiredLocksAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _serviceProvider.CreateScope();
            var repository = scope.ServiceProvider.GetRequiredService<IOutboxRepository>();
            var publishingService = scope.ServiceProvider.GetRequiredService<IMessagePublishingService>();

            var expiredLocks = await repository.GetExpiredLocksAsync(cancellationToken);

            if (expiredLocks.Count > 0)
            {
                _logger.LogWarning(
                    "Found {Count} messages with expired locks, releasing them",
                    expiredLocks.Count);

                _health.HasExpiredLocks = true;

                foreach (var message in expiredLocks)
                {
                    await publishingService.ReleaseLockAsync(message.Id, cancellationToken);
                }
            }
            else
            {
                _health.HasExpiredLocks = false;
            }

            _health.LockedMessagesCount = expiredLocks.Count;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking for expired locks");
        }
    }

    /// <summary>
    /// Checks the age of the oldest unprocessed message and logs a warning when it
    /// exceeds <see cref="OutboxProcessorOptions.OldestMessageAgeThresholdMinutes"/>.
    /// Updates <see cref="HealthMetrics.OldestMessageAge"/> so health-check consumers
    /// can surface this data.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token indicating when the operation should be cancelled.</param>
    private async Task CheckOldestMessageAgeAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _serviceProvider.CreateScope();
            var repository = scope.ServiceProvider.GetRequiredService<IOutboxRepository>();

            var oldestCreatedAt = await repository.GetOldestPendingMessageCreatedAtAsync(cancellationToken);

            if (oldestCreatedAt.HasValue)
            {
                var age = DateTime.UtcNow - oldestCreatedAt.Value;
                _health.OldestMessageAge = age;

                var threshold = TimeSpan.FromMinutes(_options.OldestMessageAgeThresholdMinutes);
                if (age > threshold)
                {
                    _logger.LogWarning(
                        "Oldest unprocessed outbox message is {AgeMinutes:F1} minutes old, which exceeds the threshold of {ThresholdMinutes} minutes. Check for processing failures.",
                        age.TotalMinutes,
                        _options.OldestMessageAgeThresholdMinutes);
                }
            }
            else
            {
                _health.OldestMessageAge = null;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error checking oldest message age");
        }
    }

    /// <summary>
    /// Gets current health status of the processor
    /// </summary>
    /// <returns>The current health metrics of the outbox processor.</returns>
    public HealthMetrics GetHealth() => _health;

    [LoggerMessage(EventId = 1001, Level = LogLevel.Information,
        Message = "Outbox processor started. BatchSize: {BatchSize}, DelayBetweenBatches: {DelayBetweenBatches}ms")]
    private partial void LogProcessorStarted(int batchSize, int delayBetweenBatches);

    [LoggerMessage(EventId = 1002, Level = LogLevel.Information,
        Message = "Outbox processor stopped")]
    private partial void LogProcessorStopped();

    [LoggerMessage(EventId = 1003, Level = LogLevel.Debug,
        Message = "Outbox batch started. BatchSize: {BatchSize}")]
    private partial void LogBatchStarted(int batchSize);

    [LoggerMessage(EventId = 1004, Level = LogLevel.Debug,
        Message = "Outbox batch finished. Processed: {Processed}, Failed: {Failed}, ElapsedMs: {ElapsedMs:F1}")]
    private partial void LogBatchFinished(int processed, int failed, double elapsedMs);
}
