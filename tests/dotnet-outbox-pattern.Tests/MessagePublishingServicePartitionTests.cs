#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using DotnetOutboxPattern.Data;
using DotnetOutboxPattern.Domain;
using DotnetOutboxPattern.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;

namespace DotnetOutboxPattern.Tests;

/// <summary>
/// Unit tests for <see cref="MessagePublishingService.ProcessPartitionAsync"/>, covering the
/// in-order guarantee: messages in a partition are published one at a time in CreatedAt order,
/// and a failed or skipped message stops the partition so that later messages cannot overtake it.
/// </summary>
public sealed class MessagePublishingServicePartitionTests
{
    private const string PartitionKey = "partition-1";
    private const int BatchSize = 10;

    private readonly Mock<IOutboxRepository> _outboxRepoMock;
    private readonly Mock<IDeadLetterRepository> _dlRepoMock;
    private readonly Mock<IMessagePublisher> _publisherMock;
    private readonly Mock<ILogger<MessagePublishingService>> _loggerMock;
    private readonly PublishingOptions _options;
    private readonly MessagePublishingService _sut;

    /// <summary>
    /// Initializes a new instance of the <see cref="MessagePublishingServicePartitionTests"/> class
    /// with mocked repository and publisher, and batch claiming disabled so the legacy
    /// GetPendingByPartitionAsync query is used.
    /// </summary>
    public MessagePublishingServicePartitionTests()
    {
        _outboxRepoMock = new Mock<IOutboxRepository>();
        _dlRepoMock = new Mock<IDeadLetterRepository>();
        _publisherMock = new Mock<IMessagePublisher>();
        _loggerMock = new Mock<ILogger<MessagePublishingService>>();
        _options = new PublishingOptions { MaxRetries = 5, UseBatchClaiming = false };
        _sut = new MessagePublishingService(
            _outboxRepoMock.Object,
            _dlRepoMock.Object,
            _publisherMock.Object,
            _loggerMock.Object,
            _options);
    }

    /// <summary>
    /// Tests that messages are handed to the publisher in the order the repository returns them,
    /// which is CreatedAt ascending for the partition query.
    /// </summary>
    [Fact]
    public async Task ProcessPartitionAsync_MessagesOrderedByCreatedAt_PublishesInCreatedAtOrder()
    {
        // Arrange
        var baseTime = DateTime.UtcNow.AddMinutes(-10);
        var messages = new List<OutboxMessage>
        {
            CreateMessage(baseTime),
            CreateMessage(baseTime.AddSeconds(1)),
            CreateMessage(baseTime.AddSeconds(2))
        };
        SetupPartitionQuery(messages);

        var publishedIds = new List<Guid>();
        _publisherMock
            .Setup(p => p.PublishAsync(It.IsAny<OutboxMessage>(), It.IsAny<CancellationToken>()))
            .Callback<OutboxMessage, CancellationToken>((m, _) => publishedIds.Add(m.Id))
            .Returns(Task.CompletedTask);

        // Act
        var result = await _sut.ProcessPartitionAsync(PartitionKey, BatchSize);

        // Assert
        result.Success.Should().BeTrue();
        result.ProcessedCount.Should().Be(3);
        publishedIds.Should().Equal(messages.Select(m => m.Id));
    }

    /// <summary>
    /// Tests that a publisher failure on the second of three messages stops the partition:
    /// the first message is processed, the failed one is counted once, and the third is never published.
    /// </summary>
    [Fact]
    public async Task ProcessPartitionAsync_PublisherFailsOnSecondMessage_StopsAndDoesNotPublishThird()
    {
        // Arrange
        var baseTime = DateTime.UtcNow.AddMinutes(-10);
        var first = CreateMessage(baseTime);
        var second = CreateMessage(baseTime.AddSeconds(1));
        var third = CreateMessage(baseTime.AddSeconds(2));
        SetupPartitionQuery(new List<OutboxMessage> { first, second, third });

        _publisherMock
            .Setup(p => p.PublishAsync(It.Is<OutboxMessage>(m => m.Id == second.Id), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("broker unavailable"));

        // Act
        var result = await _sut.ProcessPartitionAsync(PartitionKey, BatchSize);

        // Assert
        result.Success.Should().BeTrue();
        result.ProcessedCount.Should().Be(1);
        result.ProcessedMessageIds.Should().Equal(first.Id);
        result.FailedCount.Should().Be(1);
        result.FailedMessageIds.Should().Equal(second.Id);
        _publisherMock.Verify(p => p.PublishAsync(It.Is<OutboxMessage>(m => m.Id == third.Id), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    /// Tests that a not-yet-due message in the middle of a partition is treated as skipped rather than failed:
    /// the partition stops there so the later message cannot overtake it, and neither counter is incremented for it.
    /// </summary>
    [Fact]
    public async Task ProcessPartitionAsync_NotYetDueMessageInMiddle_StopsWithoutCountingItAsFailed()
    {
        // Arrange
        var baseTime = DateTime.UtcNow.AddMinutes(-10);
        var first = CreateMessage(baseTime);
        var scheduled = CreateMessage(baseTime.AddSeconds(1));
        scheduled.ScheduledFor = DateTime.UtcNow.AddHours(1);
        var third = CreateMessage(baseTime.AddSeconds(2));
        SetupPartitionQuery(new List<OutboxMessage> { first, scheduled, third });

        // Act
        var result = await _sut.ProcessPartitionAsync(PartitionKey, BatchSize);

        // Assert
        result.Success.Should().BeTrue();
        result.ProcessedCount.Should().Be(1);
        result.ProcessedMessageIds.Should().Equal(first.Id);
        result.FailedCount.Should().Be(0);
        result.FailedMessageIds.Should().BeEmpty();
        _publisherMock.Verify(p => p.PublishAsync(It.Is<OutboxMessage>(m => m.Id == scheduled.Id), It.IsAny<CancellationToken>()), Times.Never);
        _publisherMock.Verify(p => p.PublishAsync(It.Is<OutboxMessage>(m => m.Id == third.Id), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    /// Tests that a null partition key is rejected with <see cref="ArgumentNullException"/>.
    /// </summary>
    [Fact]
    public async Task ProcessPartitionAsync_NullPartitionKey_ThrowsArgumentNullException()
    {
        // Act
        var act = () => _sut.ProcessPartitionAsync(null!, BatchSize);

        // Assert
        await act.Should().ThrowAsync<ArgumentNullException>().WithParameterName("partitionKey");
    }

    /// <summary>
    /// Tests that an exception from the repository is reported in the result instead of being thrown,
    /// with <see cref="OutboxProcessingResult.Success"/> false and the error message populated.
    /// </summary>
    [Fact]
    public async Task ProcessPartitionAsync_RepositoryThrows_ReturnsFailedResultWithErrorMessage()
    {
        // Arrange
        _outboxRepoMock
            .Setup(r => r.GetPendingByPartitionAsync(PartitionKey, BatchSize, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("database unreachable"));

        // Act
        var result = await _sut.ProcessPartitionAsync(PartitionKey, BatchSize);

        // Assert
        result.Success.Should().BeFalse();
        result.ErrorMessage.Should().Be("database unreachable");
        result.ProcessedCount.Should().Be(0);
        _publisherMock.Verify(p => p.PublishAsync(It.IsAny<OutboxMessage>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private void SetupPartitionQuery(List<OutboxMessage> messages)
    {
        _outboxRepoMock
            .Setup(r => r.GetPendingByPartitionAsync(PartitionKey, BatchSize, It.IsAny<CancellationToken>()))
            .ReturnsAsync(messages);
    }

    private static OutboxMessage CreateMessage(DateTime createdAt)
    {
        return new OutboxMessage
        {
            Id = Guid.NewGuid(),
            IdempotencyKey = $"key-{Guid.NewGuid()}",
            AggregateId = "partition-agg",
            AggregateType = "TestAggregate",
            EventType = EventType.Created,
            EventData = "{\"test\":true}",
            EventTypeName = "TestEvent",
            Topic = "tests.created",
            State = OutboxMessageState.Pending,
            MaxPublishAttempts = 5,
            CreatedAt = createdAt
        };
    }
}
