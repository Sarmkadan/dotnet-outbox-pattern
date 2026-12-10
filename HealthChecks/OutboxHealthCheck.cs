#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using DotnetOutboxPattern.Configuration;
using DotnetOutboxPattern.Data;
using DotnetOutboxPattern.Caching;

namespace DotnetOutboxPattern.HealthChecks;

/// <summary>
/// Health check for the outbox pattern that measures message processing lag and pending count.
/// Reports Degraded when lag exceeds DegradedLagThreshold or pending count exceeds DegradedPendingCountThreshold.
/// Reports Unhealthy when lag exceeds UnhealthyLagThreshold or pending count exceeds UnhealthyPendingCountThreshold.
/// Results are cached for CacheDuration to avoid excessive database load from aggressive health probes.
/// </summary>
public sealed class OutboxHealthCheck : IHealthCheck
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<OutboxHealthCheck> _logger;
    private readonly ICacheService _cacheService;
    private readonly OutboxHealthCheckOptions _options;

    /// <summary>
    /// Initializes a new instance of the <see cref="OutboxHealthCheck"/> class.
    /// </summary>
    /// <param name="serviceProvider">The service provider for creating scopes.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="cacheService">The cache service for caching health check results.</param>
    /// <param name="options">The health check options.</param>
    /// <exception cref="ArgumentNullException">Thrown when any parameter is null.</exception>
    public OutboxHealthCheck(
        IServiceProvider serviceProvider,
        ILogger<OutboxHealthCheck> logger,
        ICacheService cacheService,
        IOptions<OutboxHealthCheckOptions> options)
    {
        _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _cacheService = cacheService ?? throw new ArgumentNullException(nameof(cacheService));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
    }

    /// <summary>
    /// Performs the health check by measuring outbox message lag and pending count.
    /// </summary>
    /// <param name="context">The health check context.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A health check result indicating the status of the outbox.</returns>
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        var cacheKey = $"healthcheck:{_options.HealthCheckName}";

        // Try to get cached result first
        var cachedResult = await _cacheService.GetAsync<HealthCheckResult?>(cacheKey);
        if (cachedResult.HasValue)
        {
            _logger.LogDebug("Returning cached health check result for {HealthCheckName}", _options.HealthCheckName);
            return cachedResult.Value;
        }

        try
        {
            using var scope = _serviceProvider.CreateScope();
            var repository = scope.ServiceProvider.GetRequiredService<IOutboxRepository>();

            // Get the oldest pending message creation time
            var oldestPendingCreatedAt = await repository.GetOldestPendingMessageCreatedAtAsync(cancellationToken);

            // Get the pending message count
            var pendingCount = await repository.GetPendingCountAsync(cancellationToken);

            var now = DateTime.UtcNow;
            TimeSpan? lag = null;

            if (oldestPendingCreatedAt.HasValue)
            {
                lag = now - oldestPendingCreatedAt.Value;
            }

            // Determine health status based on thresholds
            var status = DetermineHealthStatus(lag, pendingCount);

            // Build data dictionary for the health check result
            var data = new Dictionary<string, object>
            {
                ["pendingCount"] = pendingCount,
                ["oldestPendingMessageAge"] = lag?.ToString(@"hh\:mm\:ss") ?? "none",
                ["degradedLagThreshold"] = _options.DegradedLagThreshold.ToString(@"hh\:mm\:ss"),
                ["unhealthyLagThreshold"] = _options.UnhealthyLagThreshold.ToString(@"hh\:mm\:ss"),
                ["degradedPendingCountThreshold"] = _options.DegradedPendingCountThreshold,
                ["unhealthyPendingCountThreshold"] = _options.UnhealthyPendingCountThreshold,
            };

            if (lag.HasValue)
            {
                data["lagSeconds"] = lag.Value.TotalSeconds;
            }

            var result = new HealthCheckResult(
                status,
                GetStatusDescription(status, lag, pendingCount),
                data: data);

            // Cache the result
            await _cacheService.SetAsync(cacheKey, result, _options.CacheDuration);

            _logger.LogDebug(
                "Health check completed for {HealthCheckName}: {Status}, Lag: {Lag}, Pending: {PendingCount}",
                _options.HealthCheckName,
                status,
                lag?.ToString(@"hh\:mm\:ss") ?? "N/A",
                pendingCount);

            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error performing outbox health check");

            var errorData = new Dictionary<string, object>
            {
                ["error"] = ex.Message,
                ["exceptionType"] = ex.GetType().Name
            };

            var errorResult = HealthCheckResult.Unhealthy(
                "Health check failed due to an exception",
                ex,
                errorData);

            // Cache error result for a shorter duration to allow recovery
            await _cacheService.SetAsync(cacheKey, errorResult, TimeSpan.FromSeconds(5));

            return errorResult;
        }
    }

    /// <summary>
    /// Determines the health status based on lag and pending count thresholds.
    /// </summary>
    /// <param name="lag">The age of the oldest pending message, or null if no pending messages.</param>
    /// <param name="pendingCount">The number of pending messages.</param>
    /// <returns>The health status.</returns>
    private HealthStatus DetermineHealthStatus(TimeSpan? lag, int pendingCount)
    {
        // No pending messages = healthy
        if (!lag.HasValue && pendingCount == 0)
        {
            return HealthStatus.Healthy;
        }

        // Check unhealthy thresholds first (most severe)
        if (lag.HasValue && lag.Value >= _options.UnhealthyLagThreshold)
        {
            return HealthStatus.Unhealthy;
        }

        if (pendingCount >= _options.UnhealthyPendingCountThreshold)
        {
            return HealthStatus.Unhealthy;
        }

        // Check degraded thresholds
        if (lag.HasValue && lag.Value >= _options.DegradedLagThreshold)
        {
            return HealthStatus.Degraded;
        }

        if (pendingCount >= _options.DegradedPendingCountThreshold)
        {
            return HealthStatus.Degraded;
        }

        return HealthStatus.Healthy;
    }

    /// <summary>
    /// Gets a human-readable description of the health status.
    /// </summary>
    /// <param name="status">The health status.</param>
    /// <param name="lag">The age of the oldest pending message.</param>
    /// <param name="pendingCount">The number of pending messages.</param>
    /// <returns>A description string.</returns>
    private static string GetStatusDescription(HealthStatus status, TimeSpan? lag, int pendingCount)
    {
        var lagStr = lag.HasValue ? lag.Value.ToString(@"hh\:mm\:ss") : "none";

        return status switch
        {
            HealthStatus.Healthy => $"Outbox is healthy. Pending messages: {pendingCount}, Oldest lag: {lagStr}",
            HealthStatus.Degraded => $"Outbox is degraded. Pending messages: {pendingCount}, Oldest lag: {lagStr}",
            HealthStatus.Unhealthy => $"Outbox is unhealthy. Pending messages: {pendingCount}, Oldest lag: {lagStr}",
            _ => $"Outbox status unknown. Pending messages: {pendingCount}, Oldest lag: {lagStr}"
        };
    }
}