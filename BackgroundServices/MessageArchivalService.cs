#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Hosting;
using DotnetOutboxPattern.Data;

namespace DotnetOutboxPattern.BackgroundServices;

/// <summary>
/// Background service that automatically archives old published messages
/// Improves database performance by removing processed messages from active tables
/// </summary>
public sealed class MessageArchivalService : BackgroundService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<MessageArchivalService> _logger;
    private readonly MessageArchivalOptions _options;

    public MessageArchivalService(
        IServiceProvider serviceProvider,
        ILogger<MessageArchivalService> logger,
        MessageArchivalOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(serviceProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _serviceProvider = serviceProvider;
        _logger = logger;
        _options = options ?? new MessageArchivalOptions();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("Message archival service is disabled");
            return;
        }

        _logger.LogInformation("Message archival service started");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ArchiveOldMessagesAsync(stoppingToken);
                await Task.Delay(_options.ArchivalIntervalMs, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                _logger.LogInformation("Message archival service cancelled");
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in message archival service");
                await Task.Delay(60000, stoppingToken); // Wait a minute before retrying
            }
        }

        _logger.LogInformation("Message archival service stopped");
    }

    private async Task ArchiveOldMessagesAsync(CancellationToken cancellationToken)
    {
        using var scope = _serviceProvider.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IOutboxRepository>();

        var cutoffDate = DateTime.UtcNow.AddDays(-_options.ArchiveDaysThreshold);

        await repository.ArchiveOldMessagesAsync(cutoffDate, cancellationToken);

        _logger.LogInformation("Archived messages published before {CutoffDate}", cutoffDate);

        if (_options.DeleteArchivedAfterDays is int retentionDays)
        {
            var deleteCutoffDate = DateTime.UtcNow.AddDays(-retentionDays);

            var deletedCount = await repository.DeleteArchivedMessagesAsync(deleteCutoffDate, cancellationToken);

            _logger.LogInformation("Deleted {DeletedCount} archived messages published before {CutoffDate}", deletedCount, deleteCutoffDate);
        }
    }
}

/// <summary>
/// Configuration options for message archival
/// </summary>
public sealed class MessageArchivalOptions : IValidatableObject
{
    /// <summary>
    /// Whether the archival service runs. Opt-in: when false the hosted service returns immediately (default: false)
    /// </summary>
    public bool Enabled { get; set; } = false;

    /// <summary>
    /// How many days old a message must be before archival (default: 30 days)
    /// </summary>
    public int ArchiveDaysThreshold { get; set; } = 30;

    /// <summary>
    /// Days after publication at which archived messages are deleted. Null keeps archived messages forever (default: null).
    /// Must be greater than or equal to <see cref="ArchiveDaysThreshold"/> when set.
    /// </summary>
    public int? DeleteArchivedAfterDays { get; set; }

    /// <summary>
    /// How often to run archival check (default: every 6 hours)
    /// </summary>
    public int ArchivalIntervalMs { get; set; } = 6 * 60 * 60 * 1000;

    /// <summary>
    /// Maximum messages to archive per batch
    /// </summary>
    public int BatchSize { get; set; } = 5000;

    /// <summary>
    /// Validates the archival thresholds and their relationship.
    /// </summary>
    /// <param name="validationContext">The validation context.</param>
    /// <returns>Validation failures; empty when the options are valid.</returns>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (ArchiveDaysThreshold <= 0)
        {
            yield return new ValidationResult(
                "ArchiveDaysThreshold must be greater than 0",
                [nameof(ArchiveDaysThreshold)]);
        }

        if (ArchivalIntervalMs <= 0)
        {
            yield return new ValidationResult(
                "ArchivalIntervalMs must be greater than 0",
                [nameof(ArchivalIntervalMs)]);
        }

        if (DeleteArchivedAfterDays is int retentionDays)
        {
            if (retentionDays <= 0)
            {
                yield return new ValidationResult(
                    "DeleteArchivedAfterDays must be greater than 0 when set",
                    [nameof(DeleteArchivedAfterDays)]);
            }
            else if (retentionDays < ArchiveDaysThreshold)
            {
                yield return new ValidationResult(
                    "DeleteArchivedAfterDays must be greater than or equal to ArchiveDaysThreshold",
                    [nameof(DeleteArchivedAfterDays), nameof(ArchiveDaysThreshold)]);
            }
        }
    }
}
