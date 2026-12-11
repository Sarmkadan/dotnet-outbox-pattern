#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Text.Json;
using DotnetOutboxPattern.Domain;
using DotnetOutboxPattern.Formatters;
using FluentAssertions;

namespace DotnetOutboxPattern.Tests;

/// <summary>
/// Tests for <see cref="JsonFormatter"/>: top-level export shape, parsing of valid JSON
/// event data and metadata, string fallback for invalid JSON, and null optional fields.
/// </summary>
public sealed class JsonFormatterTests
{
    [Fact]
    public void Format_ValidJsonEventDataAndMetadata_EmitsParsedObjects()
    {
        // Arrange
        var message = CreateMessage(
            eventData: """{"orderId":42,"items":["a","b"]}""",
            metadata: """{"source":"api"}""");
        var formatter = new JsonFormatter();

        // Act
        using var document = JsonDocument.Parse(formatter.Format([message]));
        var exported = document.RootElement.GetProperty("messages")[0];

        // Assert
        exported.GetProperty("eventData").ValueKind.Should().Be(JsonValueKind.Object);
        exported.GetProperty("eventData").GetProperty("orderId").GetInt32().Should().Be(42);
        exported.GetProperty("eventData").GetProperty("items").GetArrayLength().Should().Be(2);
        exported.GetProperty("metadata").ValueKind.Should().Be(JsonValueKind.Object);
        exported.GetProperty("metadata").GetProperty("source").GetString().Should().Be("api");
    }

    [Fact]
    public void Format_InvalidJsonEventDataAndMetadata_EmitsRawStringsWithoutThrowing()
    {
        // Arrange
        var message = CreateMessage(eventData: "not {json", metadata: "key=value");
        var formatter = new JsonFormatter();

        // Act
        var act = () => formatter.Format([message]);

        // Assert
        act.Should().NotThrow();
        using var document = JsonDocument.Parse(act());
        var exported = document.RootElement.GetProperty("messages")[0];
        exported.GetProperty("eventData").ValueKind.Should().Be(JsonValueKind.String);
        exported.GetProperty("eventData").GetString().Should().Be("not {json");
        exported.GetProperty("metadata").ValueKind.Should().Be(JsonValueKind.String);
        exported.GetProperty("metadata").GetString().Should().Be("key=value");
    }

    [Fact]
    public void Format_Messages_ProducesObjectWithMessagesExportedAtAndCount()
    {
        // Arrange
        var messages = new List<OutboxMessage> { CreateMessage(), CreateMessage() };
        var formatter = new JsonFormatter();
        var before = DateTime.UtcNow.AddSeconds(-5);

        // Act
        using var document = JsonDocument.Parse(formatter.Format(messages));
        var root = document.RootElement;

        // Assert
        root.ValueKind.Should().Be(JsonValueKind.Object);
        root.GetProperty("messages").GetArrayLength().Should().Be(2);
        root.GetProperty("count").GetInt32().Should().Be(2);
        root.GetProperty("exportedAt").GetDateTime().Should().BeOnOrAfter(before);
    }

    [Fact]
    public void Format_EmptyList_ReturnsEmptyMessagesArrayAndZeroCount()
    {
        // Arrange
        var formatter = new JsonFormatter();

        // Act
        using var document = JsonDocument.Parse(formatter.Format([]));
        var root = document.RootElement;

        // Assert
        root.GetProperty("messages").ValueKind.Should().Be(JsonValueKind.Array);
        root.GetProperty("messages").GetArrayLength().Should().Be(0);
        root.GetProperty("count").GetInt32().Should().Be(0);
        root.TryGetProperty("exportedAt", out _).Should().BeTrue();
    }

    [Fact]
    public void Format_NullOptionalFields_DoesNotThrowAndExportsThemAsAbsentOrNull()
    {
        // Arrange
        var message = CreateMessage(metadata: null);
        message.ErrorMessage = null;
        message.PublishedAt = null;
        message.PartitionKey = null;
        message.CorrelationId = null;
        message.CausationId = null;
        var formatter = new JsonFormatter();

        // Act
        var act = () => formatter.Format([message]);

        // Assert
        act.Should().NotThrow();
        using var document = JsonDocument.Parse(act());
        var exported = document.RootElement.GetProperty("messages")[0];
        foreach (var name in new[] { "errorMessage", "publishedAt", "partitionKey", "correlationId", "causationId", "metadata" })
        {
            var present = exported.TryGetProperty(name, out var value);
            (!present || value.ValueKind == JsonValueKind.Null).Should().BeTrue(because: $"'{name}' is null");
        }
        exported.GetProperty("state").GetString().Should().Be(OutboxMessageState.Pending.ToString());
    }

    private static OutboxMessage CreateMessage(string eventData = """{"id":1}""", string? metadata = null)
    {
        return new OutboxMessage
        {
            IdempotencyKey = Guid.NewGuid().ToString(),
            AggregateId = "agg-1",
            AggregateType = "Order",
            EventType = EventType.Created,
            EventTypeName = "OrderCreated",
            EventData = eventData,
            Topic = "orders",
            Metadata = metadata
        };
    }
}
