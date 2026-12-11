#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Xml.Linq;
using DotnetOutboxPattern.Domain;
using DotnetOutboxPattern.Formatters;
using FluentAssertions;

namespace DotnetOutboxPattern.Tests;

/// <summary>
/// Tests for <see cref="XmlFormatter"/>: root attributes, one element per message,
/// omission of absent optional elements, and well-formed output for markup and control characters.
/// </summary>
public sealed class XmlFormatterTests
{
    [Fact]
    public void Format_Messages_RootHasCountAndExportedAtAttributesAndOneMessageElementEach()
    {
        // Arrange
        var messages = new List<OutboxMessage> { CreateMessage(), CreateMessage() };
        var formatter = new XmlFormatter();
        var before = DateTimeOffset.UtcNow.AddSeconds(-5);

        // Act
        var document = XDocument.Parse(formatter.Format(messages));
        var root = document.Root!;

        // Assert
        root.Name.LocalName.Should().Be("OutboxMessages");
        root.Attribute("count")!.Value.Should().Be("2");
        DateTimeOffset.Parse(root.Attribute("exportedAt")!.Value).Should().BeOnOrAfter(before);
        root.Elements("Message").Should().HaveCount(2);
        root.Elements("Message").First().Element("EventType")!.Value.Should().Be("OrderCreated");
    }

    [Fact]
    public void Format_EmptyList_ReturnsRootWithZeroCountAndNoMessageElements()
    {
        // Arrange
        var formatter = new XmlFormatter();

        // Act
        var document = XDocument.Parse(formatter.Format([]));
        var root = document.Root!;

        // Assert
        root.Name.LocalName.Should().Be("OutboxMessages");
        root.Attribute("count")!.Value.Should().Be("0");
        root.Attribute("exportedAt").Should().NotBeNull();
        root.Elements().Should().BeEmpty();
    }

    [Fact]
    public void Format_AbsentOptionalFields_OmitsPublishedAtErrorMessagePartitionKeyCorrelationIdAndEventData()
    {
        // Arrange
        var message = CreateMessage(eventData: string.Empty);
        message.PublishedAt = null;
        message.ErrorMessage = null;
        message.PartitionKey = null;
        message.CorrelationId = null;
        var formatter = new XmlFormatter();

        // Act
        var element = XDocument.Parse(formatter.Format([message])).Root!.Element("Message")!;

        // Assert
        element.Element("PublishedAt").Should().BeNull();
        element.Element("ErrorMessage").Should().BeNull();
        element.Element("PartitionKey").Should().BeNull();
        element.Element("CorrelationId").Should().BeNull();
        element.Element("EventData").Should().BeNull();
        element.Element("Id").Should().NotBeNull();
        element.Element("CreatedAt").Should().NotBeNull();
    }

    [Fact]
    public void Format_PresentOptionalFields_ArePublishedWithTheirValues()
    {
        // Arrange
        var publishedAt = new DateTime(2025, 3, 1, 12, 0, 0, DateTimeKind.Utc);
        var message = CreateMessage(eventData: """{"orderId":42}""");
        message.PublishedAt = publishedAt;
        message.PartitionKey = "tenant-a";
        message.CorrelationId = "corr-1";
        var formatter = new XmlFormatter();

        // Act
        var element = XDocument.Parse(formatter.Format([message])).Root!.Element("Message")!;

        // Assert
        DateTime.Parse(element.Element("PublishedAt")!.Value, null, System.Globalization.DateTimeStyles.RoundtripKind)
            .Should().Be(publishedAt);
        element.Element("PartitionKey")!.Value.Should().Be("tenant-a");
        element.Element("CorrelationId")!.Value.Should().Be("corr-1");
        element.Element("EventData")!.Value.Should().Be("""{"orderId":42}""");
    }

    [Fact]
    public void Format_ErrorMessageWithMarkupAndAmpersand_ParsesAndRoundTripsText()
    {
        // Arrange
        const string error = "<b>failed</b> & retried <![CDATA[x]]>";
        var message = CreateMessage();
        message.ErrorMessage = error;
        var formatter = new XmlFormatter();

        // Act
        var act = () => XDocument.Parse(formatter.Format([message]));

        // Assert
        act.Should().NotThrow();
        act().Root!.Element("Message")!.Element("ErrorMessage")!.Value.Should().Be(error);
    }

    [Fact]
    public void Format_ErrorMessageWithControlCharacters_ProducesWellFormedXml()
    {
        // Arrange
        var message = CreateMessage();
        message.ErrorMessage = "ok\tline\n\u0001bad\u000B\u0008end";
        var formatter = new XmlFormatter();

        // Act
        var act = () => XDocument.Parse(formatter.Format([message]));

        // Assert
        act.Should().NotThrow();
        act().Root!.Element("Message")!.Element("ErrorMessage")!.Value.Should().Be("ok\tline\nbadend");
    }

    private static OutboxMessage CreateMessage(string eventData = """{"id":1}""")
    {
        return new OutboxMessage
        {
            IdempotencyKey = Guid.NewGuid().ToString(),
            AggregateId = "agg-1",
            AggregateType = "Order",
            EventType = EventType.Created,
            EventTypeName = "OrderCreated",
            EventData = eventData,
            Topic = "orders"
        };
    }
}
