#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Collections;
using System.Net;
using System.Reflection;
using DotnetOutboxPattern.Middleware;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace DotnetOutboxPattern.Tests;

/// <summary>
/// Unit tests for <see cref="RateLimitingMiddleware"/> client bucketing, tracked-client cap and response headers.
/// </summary>
public sealed class RateLimitingMiddlewareTests
{
    private static readonly RequestDelegate OkNext = ctx =>
    {
        ctx.Response.StatusCode = StatusCodes.Status200OK;
        return Task.CompletedTask;
    };

    /// <summary>
    /// Tests that rotating the X-Api-Key header from one IP address does not reset the rate limit.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_RotatingApiKeysFromSameIp_StillLimited()
    {
        // Arrange
        var middleware = CreateMiddleware(new RateLimitingOptions { RequestsPerWindow = 3, WindowSeconds = 60 });
        var statusCodes = new List<int>();

        // Act
        for (var i = 0; i < 5; i++)
        {
            var context = CreateContext("203.0.113.7", apiKey: $"random-key-{i}");
            await middleware.InvokeAsync(context);
            statusCodes.Add(context.Response.StatusCode);
        }

        // Assert
        statusCodes.Should().Equal(200, 200, 200, 429, 429);
    }

    /// <summary>
    /// Tests that a partition key returned by <see cref="RateLimitingOptions.ClientPartitioner"/> is shared across IP addresses,
    /// so a validated identity is limited together regardless of where requests come from.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_SamePartitionFromDifferentIps_SharesLimit()
    {
        // Arrange
        var options = new RateLimitingOptions
        {
            RequestsPerWindow = 2,
            WindowSeconds = 60,
            ClientPartitioner = ctx => ctx.Items["UserId"] as string
        };
        var middleware = CreateMiddleware(options);

        // Act
        var first = CreateContext("203.0.113.1");
        first.Items["UserId"] = "user-42";
        var second = CreateContext("203.0.113.2");
        second.Items["UserId"] = "user-42";
        var third = CreateContext("203.0.113.3");
        third.Items["UserId"] = "user-42";

        await middleware.InvokeAsync(first);
        await middleware.InvokeAsync(second);
        await middleware.InvokeAsync(third);

        // Assert
        first.Response.StatusCode.Should().Be(200);
        second.Response.StatusCode.Should().Be(200);
        third.Response.StatusCode.Should().Be(429);
    }

    /// <summary>
    /// Tests that a request over the tracked-client cap is handled without throwing and that the number of tracked clients stays at the cap.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_MoreClientsThanMaxTrackedClients_HandledAndCapped()
    {
        // Arrange
        var middleware = CreateMiddleware(new RateLimitingOptions { MaxTrackedClients = 2 });

        // Act
        var act = async () =>
        {
            for (var i = 1; i <= 5; i++)
            {
                var context = CreateContext($"198.51.100.{i}");
                await middleware.InvokeAsync(context);
                context.Response.StatusCode.Should().Be(200);
            }
        };

        // Assert
        await act.Should().NotThrowAsync();
        GetTrackedClientCount(middleware).Should().Be(2);
    }

    /// <summary>
    /// Tests that a limited response carries Retry-After and the X-RateLimit-* headers, and allowed responses carry the X-RateLimit-* headers.
    /// </summary>
    [Fact]
    public async Task InvokeAsync_LimitExceeded_SetsRetryAfterAndRateLimitHeaders()
    {
        // Arrange
        var middleware = CreateMiddleware(new RateLimitingOptions { RequestsPerWindow = 1, WindowSeconds = 30 });
        var allowed = CreateContext("203.0.113.9");
        var limited = CreateContext("203.0.113.9");

        // Act
        await middleware.InvokeAsync(allowed);
        await middleware.InvokeAsync(limited);

        // Assert
        allowed.Response.StatusCode.Should().Be(200);
        allowed.Response.Headers["X-RateLimit-Limit"].ToString().Should().Be("1");
        allowed.Response.Headers["X-RateLimit-Remaining"].ToString().Should().Be("0");

        limited.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
        limited.Response.Headers["Retry-After"].ToString().Should().Be("30");
        limited.Response.Headers["X-RateLimit-Limit"].ToString().Should().Be("1");
        limited.Response.Headers["X-RateLimit-Remaining"].ToString().Should().Be("0");
    }

    /// <summary>
    /// Creates the middleware under test without an application lifetime, so no cleanup loop is started.
    /// </summary>
    private static RateLimitingMiddleware CreateMiddleware(RateLimitingOptions options)
    {
        return new RateLimitingMiddleware(OkNext, NullLogger<RateLimitingMiddleware>.Instance, options);
    }

    /// <summary>
    /// Creates an HTTP context for a request from the given remote IP, optionally with an X-Api-Key header.
    /// </summary>
    private static DefaultHttpContext CreateContext(string remoteIp, string? apiKey = null)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(remoteIp);
        if (apiKey is not null)
            context.Request.Headers["X-Api-Key"] = apiKey;

        return context;
    }

    /// <summary>
    /// Reads the number of tracked clients via reflection on the private dictionary.
    /// </summary>
    private static int GetTrackedClientCount(RateLimitingMiddleware middleware)
    {
        var field = typeof(RateLimitingMiddleware).GetField("_clientLimits", BindingFlags.NonPublic | BindingFlags.Instance);
        field.Should().NotBeNull();
        return ((ICollection)field!.GetValue(middleware)!).Count;
    }
}
