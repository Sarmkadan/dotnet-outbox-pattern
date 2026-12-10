#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Globalization;
using System.Text;
using DotnetOutboxPattern.Domain;
using DotnetOutboxPattern.Formatters;
using FluentAssertions;

namespace DotnetOutboxPattern.Tests;

/// <summary>
/// Tests for <see cref="CsvFormatter"/>: RFC 4180 quoting, CSV injection neutralisation,
/// null handling and culture-independent number output.
/// </summary>
public sealed class CsvFormatterTests
{
    private const int ExpectedColumnCount = 12;
    private const int AggregateIdColumn = 2;
    private const int ErrorMessageColumn = 11;

    [Fact]
    public void Format_FieldWithEmbeddedCrLf_RoundTripsWithExpectedColumnCount()
    {
        // Arrange
        var message = CreateMessage(errorMessage: "first line\r\nsecond, line \"quoted\"");
        var formatter = new CsvFormatter();

        // Act
        var rows = ParseCsv(formatter.Format([message]));

        // Assert
        rows.Should().HaveCount(2);
        rows.Should().AllSatisfy(row => row.Should().HaveCount(ExpectedColumnCount));
        rows[1][ErrorMessageColumn].Should().Be("first line\r\nsecond, line \"quoted\"");
    }

    [Fact]
    public void Format_ErrorMessageWithBareCarriageReturn_IsQuoted()
    {
        // Arrange
        var message = CreateMessage(errorMessage: "before\rafter");
        var formatter = new CsvFormatter();

        // Act
        var rows = ParseCsv(formatter.Format([message]));

        // Assert
        rows.Should().HaveCount(2);
        rows[1].Should().HaveCount(ExpectedColumnCount);
        rows[1][ErrorMessageColumn].Should().Be("before\rafter");
    }

    [Theory]
    [InlineData("=cmd|' /C calc'!A0")]
    [InlineData("+SUM(1,1)")]
    [InlineData("-2+3")]
    [InlineData("@SUM(A1)")]
    [InlineData("\tcmd")]
    [InlineData("\rcmd")]
    public void Format_AggregateIdStartingWithFormulaCharacter_IsNeutralised(string aggregateId)
    {
        // Arrange
        var message = CreateMessage(aggregateId: aggregateId);
        var formatter = new CsvFormatter();

        // Act
        var rows = ParseCsv(formatter.Format([message]));

        // Assert
        rows[1].Should().HaveCount(ExpectedColumnCount);
        rows[1][AggregateIdColumn].Should().Be("'" + aggregateId);
    }

    [Fact]
    public void Format_FormulaInjectionPayload_IsWrittenAsQuotedFieldWithSingleQuotePrefix()
    {
        // Arrange
        var message = CreateMessage(aggregateId: "=cmd|' /C calc'!A0");
        var formatter = new CsvFormatter();

        // Act
        var output = formatter.Format([message]);

        // Assert
        output.Should().Contain(",\"'=cmd|' /C calc'!A0\",");
    }

    [Fact]
    public void Format_NullErrorMessage_EmitsEmptyQuotedField()
    {
        // Arrange
        var message = CreateMessage(errorMessage: null);
        var formatter = new CsvFormatter();

        // Act
        var output = formatter.Format([message]);
        var rows = ParseCsv(output);

        // Assert
        output.Should().EndWith(",\"\"" + Environment.NewLine);
        rows[1].Should().HaveCount(ExpectedColumnCount);
        rows[1][ErrorMessageColumn].Should().BeEmpty();
    }

    [Fact]
    public void Format_UnderGermanCulture_MatchesInvariantOutput()
    {
        // Arrange
        var message = CreateMessage(errorMessage: "boom");
        message.PublishAttempts = 1234;
        message.MaxPublishAttempts = 5000;
        var formatter = new CsvFormatter();
        var originalCulture = CultureInfo.CurrentCulture;
        var expected = formatter.Format([message]);

        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");

            // Act
            var actual = formatter.Format([message]);

            // Assert
            actual.Should().Be(expected);
            actual.Should().Contain(",1234,5000,");
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    private static OutboxMessage CreateMessage(string aggregateId = "42", string? errorMessage = null) => new()
    {
        Id = Guid.Parse("d2719a32-20fe-4c4b-a456-66c5ca0f9521"),
        IdempotencyKey = "order-42-created",
        AggregateId = aggregateId,
        AggregateType = "Order",
        EventTypeName = "OrderCreated",
        Topic = "orders.created",
        State = OutboxMessageState.Failed,
        PublishAttempts = 1,
        MaxPublishAttempts = 5,
        CreatedAt = new DateTime(2026, 9, 13, 12, 30, 0, DateTimeKind.Utc),
        PublishedAt = null,
        ErrorMessage = errorMessage,
        EventData = "{}"
    };

    /// <summary>
    /// Minimal RFC 4180 parser: quoted fields may contain commas, doubled quotes and CR/LF;
    /// unquoted CR, LF or CRLF terminates a row.
    /// </summary>
    private static List<List<string>> ParseCsv(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];

            if (inQuotes)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    inQuotes = false;
                }
                else
                {
                    field.Append(c);
                }
            }
            else if (c == '"')
            {
                inQuotes = true;
            }
            else if (c == ',')
            {
                row.Add(field.ToString());
                field.Clear();
            }
            else if (c == '\r' || c == '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                    i++;

                row.Add(field.ToString());
                field.Clear();
                rows.Add(row);
                row = new List<string>();
            }
            else
            {
                field.Append(c);
            }
        }

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }

        return rows;
    }
}
