#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using DotnetOutboxPattern.Data;
using DotnetOutboxPattern.Dtos;

namespace DotnetOutboxPattern.BackgroundServices;

/// <summary>
/// Background service that automatically purges old dead letter messages
/// Improves database performance by removing resolved/old dead letters from the table
/// </summary>
public sealed class DeadLetterCleanupService : BackgroundService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<DeadLetterCleanupService> _logger;
    private readonly DeadLetterCleanupOptions _options;

    /// <summary>
    /// Creates a new dead letter cleanup service.
    /// </summary>
    /// <param name="serviceProvider">Service provider for resolving scoped dependencies.</param>
    /// <param name="logger">Logger for cleanup diagnostics.</param>
    /// <param name="options">Configuration options for the cleanup service.</param>
    /// <exception cref="ArgumentNullException"><paramref name="serviceProvider"/> or <paramref name="logger"/> is null.</exception>
    public DeadLetterCleanupService(
        IServiceProvider serviceProvider,
        ILogger<DeadLetterCleanupService> logger,
        DeadLetterCleanupOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(serviceProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _serviceProvider = serviceProvider;
        _logger = logger;
        _options = options ?? new DeadLetterCleanupOptions();
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Dead letter cleanup service started with retention: {RetentionDays} days, interval: {IntervalMs}ms",
            _options.RetentionDays, _options.CleanupIntervalMs);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await PurgeOldDeadLettersAsync(stoppingToken);
                await Task.Delay(_options.CleanupIntervalMs, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                _logger.LogInformation("Dead letter cleanup service cancelled");
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in dead letter cleanup service");
                await Task.Delay(60000, stoppingToken); // Wait a minute before retrying
            }
        }

        _logger.LogInformation("Dead letter cleanup service stopped");
    }

    private async Task PurgeOldDeadLettersAsync(CancellationToken cancellationToken)
    {
        using var scope = _serviceProvider.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IDeadLetterRepository>();

        var request = new DeadLetterPurgeRequest
        {
            MinAgeDays = _options.RetentionDays,
            MaxAgeDays = null,
            IncludeRequeued = _options.IncludeRequeued
        };

        var result = await repository.PurgeOlderThanAsync(request, cancellationToken);

        if (result.PurgedCount > 0)
        {
            _logger.LogInformation("Purged {Count} dead letters older than {RetentionDays} days", result.PurgedCount, _options.RetentionDays);
        }
        else
        {
            _logger.LogDebug("No dead letters to purge (older than {RetentionDays} days)", _options.RetentionDays);
        }
    }
}

/// <summary>
/// Configuration options for dead letter cleanup
/// </summary>
public sealed class DeadLetterCleanupOptions
{
    /// <summary>
    /// How many days old a dead letter must be before it is purged (default: 30 days)
    /// </summary>
    public int RetentionDays { get; set; } = 30;

    /// <summary>
    /// How often to run cleanup check (default: every 24 hours)
    /// </summary>
    public int CleanupIntervalMs { get; set; } = 24 * 60 * 60 * 1000;

    /// <summary>
    /// Whether to include already requeued dead letters in the purge
    /// </summary>
    public bool IncludeRequeued { get; set; } = false;
}