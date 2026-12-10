#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Net;
using DotnetOutboxPattern.Services;
using FluentAssertions;

namespace DotnetOutboxPattern.Tests;

/// <summary>
/// Unit tests for <see cref="WebhookUrlGuard"/> SSRF checks on outbound webhook URLs.
/// </summary>
public sealed class WebhookUrlGuardTests
{
    /// <summary>
    /// Tests that loopback, private, link-local and unspecified addresses are rejected.
    /// </summary>
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("10.0.0.5")]
    [InlineData("172.16.0.1")]
    [InlineData("192.168.1.10")]
    [InlineData("169.254.169.254")]
    [InlineData("fe80::1")]
    [InlineData("fd00::1")]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    public void IsAddressAllowed_NonPublicAddress_ReturnsFalse(string address)
    {
        var result = WebhookUrlGuard.IsAddressAllowed(IPAddress.Parse(address));

        result.Should().BeFalse();
    }

    /// <summary>
    /// Tests that public IPv4 and IPv6 addresses are accepted.
    /// </summary>
    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("172.32.0.1")]
    [InlineData("2606:4700:4700::1111")]
    public void IsAddressAllowed_PublicAddress_ReturnsTrue(string address)
    {
        var result = WebhookUrlGuard.IsAddressAllowed(IPAddress.Parse(address));

        result.Should().BeTrue();
    }

    /// <summary>
    /// Tests that URLs with a non-http(s) scheme are rejected.
    /// </summary>
    [Theory]
    [InlineData("file:///etc/passwd")]
    [InlineData("ftp://8.8.8.8/file")]
    [InlineData("gopher://8.8.8.8/")]
    public async Task IsAllowedAsync_NonHttpScheme_ReturnsFalse(string url)
    {
        var result = await WebhookUrlGuard.IsAllowedAsync(new Uri(url));

        result.Should().BeFalse();
    }

    /// <summary>
    /// Tests that http(s) URLs pointing at internal literal addresses are rejected.
    /// </summary>
    [Theory]
    [InlineData("http://127.0.0.1:8080/admin")]
    [InlineData("http://[::1]/")]
    [InlineData("http://10.0.0.5/")]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    public async Task IsAllowedAsync_InternalLiteralHost_ReturnsFalse(string url)
    {
        var result = await WebhookUrlGuard.IsAllowedAsync(new Uri(url));

        result.Should().BeFalse();
    }

    /// <summary>
    /// Tests that an https URL pointing at a public literal address is allowed.
    /// </summary>
    [Fact]
    public async Task IsAllowedAsync_PublicLiteralHttps_ReturnsTrue()
    {
        var result = await WebhookUrlGuard.IsAllowedAsync(new Uri("https://8.8.8.8/hook"));

        result.Should().BeTrue();
    }
}
