#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Collections.Concurrent;
using System.Globalization;
using System.Net;

namespace DotnetOutboxPattern.Middleware;

/// <summary>
/// Rate limiting middleware using sliding window token bucket algorithm
/// Protects the API from abuse and ensures fair resource allocation
/// </summary>
public sealed class RateLimitingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<RateLimitingMiddleware> _logger;
    private readonly RateLimitingOptions _options;
    private readonly ConcurrentDictionary<string, ClientRateLimit> _clientLimits;
    private readonly object _admissionLock = new();

    /// <summary>
    /// Creates the middleware.
    /// </summary>
    /// <param name="applicationLifetime">
    /// When provided, the expired-entry cleanup loop stops at <see cref="IHostApplicationLifetime.ApplicationStopping"/>.
    /// When <c>null</c>, no cleanup loop runs; memory stays bounded by <see cref="RateLimitingOptions.MaxTrackedClients"/>.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <see cref="RateLimitingOptions.MaxTrackedClients"/> is less than 1.</exception>
    public RateLimitingMiddleware(
        RequestDelegate next,
        ILogger<RateLimitingMiddleware> logger,
        RateLimitingOptions? options = null,
        IHostApplicationLifetime? applicationLifetime = null)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = options ?? new RateLimitingOptions();
        if (_options.MaxTrackedClients < 1)
            throw new ArgumentOutOfRangeException(nameof(options), _options.MaxTrackedClients, "MaxTrackedClients must be at least 1.");

        _clientLimits = new ConcurrentDictionary<string, ClientRateLimit>();

        if (applicationLifetime is null)
            return;

        // Cleanup expired entries periodically. Failures are logged inside the loop,
        // so the continuation only has to catch a hard failure of the loop itself.
        _ = CleanupExpiredEntriesAsync(applicationLifetime.ApplicationStopping).ContinueWith(
            t => _logger.LogError(t.Exception, "Rate limit cleanup loop terminated unexpectedly"),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted,
            TaskScheduler.Default);
    }

    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var clientId = GetClientIdentifier(context);

        if (!TryAcquire(clientId, out var remaining))
        {
            // Log the remote address only: the bucket key may hold a partition value (user ID, tenant, ...) that must not be logged.
            _logger.LogWarning(
                "Rate limit exceeded for remote address {RemoteAddress}. Limit: {Limit} requests per {WindowSeconds}s",
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _options.RequestsPerWindow, _options.WindowSeconds);

            context.Response.StatusCode = (int)HttpStatusCode.TooManyRequests;
            context.Response.Headers["Retry-After"] = _options.WindowSeconds.ToString(CultureInfo.InvariantCulture);
            context.Response.Headers["X-RateLimit-Limit"] = _options.RequestsPerWindow.ToString(CultureInfo.InvariantCulture);
            context.Response.Headers["X-RateLimit-Remaining"] = "0";

            await context.Response.WriteAsync("Rate limit exceeded");
            return;
        }

        context.Response.Headers["X-RateLimit-Limit"] = _options.RequestsPerWindow.ToString(CultureInfo.InvariantCulture);
        context.Response.Headers["X-RateLimit-Remaining"] = remaining.ToString(CultureInfo.InvariantCulture);

        await _next(context);
    }

    /// <summary>
    /// Tries to consume one request slot for the client within the current fixed window
    /// </summary>
    /// <returns><c>true</c> when the request is allowed, <c>false</c> when the limit is exhausted.</returns>
    private bool TryAcquire(string clientId, out int remaining)
    {
        var now = DateTime.UtcNow;
        var windowStart = now.AddSeconds(-_options.WindowSeconds);

        var clientLimit = GetOrAddClient(clientId, now);

        // The counter is shared between concurrent requests of the same client, so the
        // read-modify-write has to be atomic. AddOrUpdate cannot provide that: its
        // factory may run more than once and lose increments.
        lock (clientLimit.SyncRoot)
        {
            if (clientLimit.WindowStart < windowStart)
            {
                clientLimit.WindowStart = now;
                clientLimit.RequestCount = 0;
            }

            clientLimit.LastRequest = now;

            if (clientLimit.RequestCount >= _options.RequestsPerWindow)
            {
                remaining = 0;
                return false;
            }

            clientLimit.RequestCount++;
            remaining = Math.Max(0, _options.RequestsPerWindow - clientLimit.RequestCount);
            return true;
        }
    }

    /// <summary>
    /// Returns the tracked state for a client. A new client is admitted only under the
    /// <see cref="RateLimitingOptions.MaxTrackedClients"/> cap; when the cap is reached the least
    /// recently seen client is evicted first.
    /// </summary>
    private ClientRateLimit GetOrAddClient(string clientId, DateTime now)
    {
        if (_clientLimits.TryGetValue(clientId, out var existing))
            return existing;

        // Only admission adds entries, and it does so under this lock, so the count cannot exceed the cap.
        lock (_admissionLock)
        {
            if (_clientLimits.TryGetValue(clientId, out existing))
                return existing;

            if (_clientLimits.Count >= _options.MaxTrackedClients)
                EvictLeastRecentlySeen();

            var created = new ClientRateLimit { WindowStart = now, LastRequest = now };
            _clientLimits[clientId] = created;
            return created;
        }
    }

    /// <summary>
    /// Removes the client whose last request is oldest. Scans all tracked clients, so it is O(n) in the cap.
    /// </summary>
    private void EvictLeastRecentlySeen()
    {
        string? oldestKey = null;
        var oldestSeen = DateTime.MaxValue;

        foreach (var kvp in _clientLimits)
        {
            var seen = kvp.Value.GetLastRequest();
            if (seen < oldestSeen)
            {
                oldestSeen = seen;
                oldestKey = kvp.Key;
            }
        }

        if (oldestKey is not null)
            _clientLimits.TryRemove(oldestKey, out _);
    }

    /// <summary>
    /// Gets the rate-limit bucket for a request. A key from <see cref="RateLimitingOptions.ClientPartitioner"/>
    /// is used only when it is non-blank; otherwise the bucket is the remote IP address. Request headers are
    /// never used as a bucket key because the client controls them.
    /// </summary>
    private string GetClientIdentifier(HttpContext context)
    {
        var partition = _options.ClientPartitioner?.Invoke(context);
        if (!string.IsNullOrWhiteSpace(partition))
            return $"partition:{partition}";

        var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return $"ip:{ip}";
    }

    /// <summary>
    /// Cleans up expired rate limit entries to prevent memory leaks. Runs until <paramref name="cancellationToken"/> is cancelled.
    /// </summary>
    private async Task CleanupExpiredEntriesAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));

        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                try
                {
                    var expiredWindow = DateTime.UtcNow.AddSeconds(-_options.WindowSeconds * 2);
                    var expiredClients = _clientLimits
                        .Where(kvp => kvp.Value.GetLastRequest() < expiredWindow)
                        .Select(kvp => kvp.Key)
                        .ToList();

                    foreach (var client in expiredClients)
                    {
                        _clientLimits.TryRemove(client, out _);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error in rate limit cleanup");
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The host is stopping; the loop ends here.
        }
    }
}

/// <summary>
/// Configuration options for rate limiting
/// </summary>
public sealed class RateLimitingOptions
{
    public int RequestsPerWindow { get; set; } = 1000;
    public int WindowSeconds { get; set; } = 60;

    /// <summary>
    /// Optional function that returns a validated client key, for example a user ID taken from an authenticated principal.
    /// Return <c>null</c> or a blank string to bucket the request by remote IP address. Must not return unverified request
    /// input such as a raw header value. Exceptions thrown by the function propagate to the request pipeline.
    /// </summary>
    public Func<HttpContext, string?>? ClientPartitioner { get; set; }

    /// <summary>
    /// Maximum number of distinct client buckets kept in memory. When the cap is reached, the least recently seen bucket
    /// is evicted to admit a new client, so an evicted client starts a fresh window. Must be at least 1; default 10000.
    /// </summary>
    public int MaxTrackedClients { get; set; } = 10_000;
}

/// <summary>
/// Tracks rate limit state for a single client
/// </summary>
internal sealed class ClientRateLimit
{
    /// <summary>
    /// Guards all mutable state of this entry against concurrent requests of the same client.
    /// </summary>
    public object SyncRoot { get; } = new();

    public DateTime WindowStart { get; set; }
    public int RequestCount { get; set; }
    public DateTime LastRequest { get; set; }

    /// <summary>
    /// Reads the last request timestamp under the entry lock.
    /// </summary>
    public DateTime GetLastRequest()
    {
        lock (SyncRoot)
        {
            return LastRequest;
        }
    }
}

/// <summary>
/// Extension method to register rate limiting middleware
/// </summary>
public static class RateLimitingMiddlewareExtensions
{
    public static IApplicationBuilder UseRateLimiting(
        this IApplicationBuilder app,
        RateLimitingOptions? options = null)
    {
        // A null argument cannot be matched to a constructor parameter by UseMiddleware's activator,
        // so always pass a concrete instance (the middleware constructor would default it anyway).
        return app.UseMiddleware<RateLimitingMiddleware>(options ?? new RateLimitingOptions());
    }
}
