#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using DotnetOutboxPattern.BackgroundServices;
using DotnetOutboxPattern.Configuration;
using DotnetOutboxPattern.Data;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace DotnetOutboxPattern.Tests;

/// <summary>
/// Tests for <see cref="MessageArchivalService"/>, its options validation and the <c>AddOutboxArchival</c> registration.
/// </summary>
public sealed class MessageArchivalServiceTests
{
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task ExecuteAsync_RetentionConfigured_ArchivesThenDeletesWithCorrectCutoffs()
    {
        // Arrange
        var calls = new List<string>();
        DateTime? archiveCutoff = null;
        DateTime? deleteCutoff = null;
        var deleted = new TaskCompletionSource();

        var repository = new Mock<IOutboxRepository>();
        repository
            .Setup(r => r.ArchiveOldMessagesAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Callback<DateTime, CancellationToken>((cutoff, _) =>
            {
                calls.Add("archive");
                archiveCutoff = cutoff;
            })
            .Returns(Task.CompletedTask);
        repository
            .Setup(r => r.DeleteArchivedMessagesAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Callback<DateTime, CancellationToken>((cutoff, _) =>
            {
                calls.Add("delete");
                deleteCutoff = cutoff;
                deleted.TrySetResult();
            })
            .ReturnsAsync(3);

        var provider = BuildProvider(repository.Object, o =>
        {
            o.Enabled = true;
            o.ArchiveDaysThreshold = 30;
            o.DeleteArchivedAfterDays = 90;
            o.ArchivalIntervalMs = 60 * 60 * 1000; // one cycle only within the test
        });
        var service = new MessageArchivalService(provider, NullLogger<MessageArchivalService>.Instance,
            provider.GetRequiredService<MessageArchivalOptions>());

        var before = DateTime.UtcNow;

        // Act
        await service.StartAsync(CancellationToken.None);
        await deleted.Task.WaitAsync(WaitTimeout);
        await service.StopAsync(CancellationToken.None);

        var after = DateTime.UtcNow;

        // Assert
        calls.Should().Equal("archive", "delete");
        archiveCutoff.Should().NotBeNull();
        deleteCutoff.Should().NotBeNull();
        archiveCutoff!.Value.Should().BeCloseTo(before.AddDays(-30), TimeSpan.FromMinutes(1));
        deleteCutoff!.Value.Should().BeCloseTo(before.AddDays(-90), TimeSpan.FromMinutes(1));
        after.Should().BeOnOrAfter(before);
        deleteCutoff.Value.Should().BeBefore(archiveCutoff.Value);
    }

    [Fact]
    public async Task ExecuteAsync_RetentionNotConfigured_ArchivesWithoutDeleting()
    {
        // Arrange
        var archived = new TaskCompletionSource();

        var repository = new Mock<IOutboxRepository>();
        repository
            .Setup(r => r.ArchiveOldMessagesAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Callback(() => archived.TrySetResult())
            .Returns(Task.CompletedTask);

        var provider = BuildProvider(repository.Object, o =>
        {
            o.Enabled = true;
            o.ArchivalIntervalMs = 60 * 60 * 1000;
        });
        var service = new MessageArchivalService(provider, NullLogger<MessageArchivalService>.Instance,
            provider.GetRequiredService<MessageArchivalOptions>());

        // Act
        await service.StartAsync(CancellationToken.None);
        await archived.Task.WaitAsync(WaitTimeout);
        await service.StopAsync(CancellationToken.None);

        // Assert
        repository.Verify(r => r.ArchiveOldMessagesAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Once);
        repository.Verify(r => r.DeleteArchivedMessagesAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ExecuteAsync_Disabled_ReturnsImmediatelyWithoutTouchingRepository()
    {
        // Arrange
        var repository = new Mock<IOutboxRepository>();
        var provider = BuildProvider(repository.Object, o => o.Enabled = false);
        var service = new MessageArchivalService(provider, NullLogger<MessageArchivalService>.Instance,
            provider.GetRequiredService<MessageArchivalOptions>());

        // Act
        await service.StartAsync(CancellationToken.None);
        var executeTask = service.ExecuteTask;

        // Assert
        executeTask.Should().NotBeNull();
        await executeTask!.WaitAsync(WaitTimeout);
        executeTask.IsCompletedSuccessfully.Should().BeTrue();
        repository.Verify(r => r.ArchiveOldMessagesAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
        repository.Verify(r => r.DeleteArchivedMessagesAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void AddOutboxArchival_Always_RegistersArchivalHostedService()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        services.AddOutboxArchival();

        // Assert
        services.Should().Contain(d =>
            d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(MessageArchivalService));
    }

    [Fact]
    public void AddOutboxArchival_ConfigureCallback_AppliesToResolvedOptions()
    {
        // Arrange
        var provider = BuildProvider(new Mock<IOutboxRepository>().Object, o =>
        {
            o.Enabled = true;
            o.ArchiveDaysThreshold = 7;
            o.DeleteArchivedAfterDays = 14;
        });

        // Act
        var options = provider.GetRequiredService<MessageArchivalOptions>();

        // Assert
        options.Enabled.Should().BeTrue();
        options.ArchiveDaysThreshold.Should().Be(7);
        options.DeleteArchivedAfterDays.Should().Be(14);
    }

    [Fact]
    public void Options_Defaults_AreDisabledAndKeepArchivedForever()
    {
        // Arrange & Act
        var options = new MessageArchivalOptions();

        // Assert
        options.Enabled.Should().BeFalse();
        options.DeleteArchivedAfterDays.Should().BeNull();
    }

    [Theory]
    [InlineData(0, 60000, null)]
    [InlineData(-1, 60000, null)]
    [InlineData(30, 0, null)]
    [InlineData(30, -5, null)]
    [InlineData(30, 60000, 0)]
    [InlineData(30, 60000, 29)]
    [InlineData(30, 60000, -1)]
    public void Validate_InvalidThresholds_Throws(int archiveDays, int intervalMs, int? retentionDays)
    {
        // Arrange
        var provider = BuildProvider(new Mock<IOutboxRepository>().Object, o =>
        {
            o.ArchiveDaysThreshold = archiveDays;
            o.ArchivalIntervalMs = intervalMs;
            o.DeleteArchivedAfterDays = retentionDays;
        });

        // Act
        var act = () => provider.GetRequiredService<IOptions<MessageArchivalOptions>>().Value;

        // Assert
        act.Should().Throw<OptionsValidationException>();
    }

    [Theory]
    [InlineData(30, null)]
    [InlineData(30, 30)]
    [InlineData(30, 365)]
    public void Validate_ValidThresholds_DoesNotThrow(int archiveDays, int? retentionDays)
    {
        // Arrange
        var provider = BuildProvider(new Mock<IOutboxRepository>().Object, o =>
        {
            o.ArchiveDaysThreshold = archiveDays;
            o.DeleteArchivedAfterDays = retentionDays;
        });

        // Act
        var act = () => provider.GetRequiredService<IOptions<MessageArchivalOptions>>().Value;

        // Assert
        act.Should().NotThrow();
    }

    private static ServiceProvider BuildProvider(IOutboxRepository repository, Action<MessageArchivalOptions> configure)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(repository);
        services.AddOutboxArchival(configure);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }
}
