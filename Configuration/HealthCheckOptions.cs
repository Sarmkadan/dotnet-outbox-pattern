#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.ComponentModel.DataAnnotations;

namespace DotnetOutboxPattern.Configuration;

/// <summary>
/// Configuration options for the outbox health check.
/// </summary>
public sealed class OutboxHealthCheckOptions
{
    /// <summary>
    /// Gets or sets the threshold for degraded health status based on message lag.
    /// Default: 1 minute.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:01", "24:00:00")]
    public TimeSpan DegradedLagThreshold { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Gets or sets the threshold for unhealthy health status based on message lag.
    /// Default: 5 minutes.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:01", "24:00:00")]
    public TimeSpan UnhealthyLagThreshold { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Gets or sets the threshold for degraded health status based on pending message count.
    /// Default: 100 messages.
    /// </summary>
    [Range(0, int.MaxValue)]
    public int DegradedPendingCountThreshold { get; set; } = 100;

    /// <summary>
    /// Gets or sets the threshold for unhealthy health status based on pending message count.
    /// Default: 1000 messages.
    /// </summary>
    [Range(0, int.MaxValue)]
    public int UnhealthyPendingCountThreshold { get; set; } = 1000;

    /// <summary>
    /// Gets or sets the cache duration for health check results to avoid excessive database queries.
    /// Default: 10 seconds.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:01", "00:05:00")]
    public TimeSpan CacheDuration { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Gets or sets the name of the health check as it appears in health check responses.
    /// Default: "outbox".
    /// </summary>
    public string HealthCheckName { get; set; } = "outbox";

    /// <summary>
    /// Gets or sets the tags associated with this health check for filtering.
    /// Default: ["outbox", "messaging"].
    /// </summary>
    public string[] Tags { get; set; } = ["outbox", "messaging"];
}