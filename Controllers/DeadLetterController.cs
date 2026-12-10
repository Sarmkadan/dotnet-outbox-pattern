#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using Microsoft.AspNetCore.Mvc;
using DotnetOutboxPattern.Domain;
using DotnetOutboxPattern.Services;
using DotnetOutboxPattern.Dtos;

namespace DotnetOutboxPattern.Controllers;

/// <summary>
/// API controller for managing dead letter queue operations
/// Provides endpoints for reviewing, requeuing, and analyzing failed messages
/// </summary>
[ApiController]
[Route("api/deadletters")]
public sealed class DeadLetterController : ControllerBase
{
    private readonly IDeadLetterService _dlService;
    private readonly INotificationService _notificationService;
    private readonly ILogger<DeadLetterController> _logger;

    public DeadLetterController(
        IDeadLetterService dlService,
        INotificationService notificationService,
        ILogger<DeadLetterController> logger)
    {
        ArgumentNullException.ThrowIfNull(dlService);
        ArgumentNullException.ThrowIfNull(notificationService);
        ArgumentNullException.ThrowIfNull(logger);

        _dlService = dlService;
        _notificationService = notificationService;
        _logger = logger;
    }

    /// <summary>
    /// Gets unreviewed dead letters - messages awaiting operator review
    /// </summary>
    /// <remarks>
    /// Route: GET api/deadletters/unreviewed
    /// </remarks>
    /// <param name="limit">The maximum number of unreviewed dead letters to return (default 100).</param>
    /// <response code="200">Returns the list of unreviewed dead letters.</response>
    /// <response code="500">If an error occurs while retrieving the dead letters.</response>
    [HttpGet("unreviewed")]
    [ProducesResponseType(typeof(List<DeadLetter>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetUnreviewedAsync([FromQuery] int limit = 100)
    {
        try
        {
            var deadLetters = await _dlService.GetUnreviewedAsync(limit);
            return Ok(deadLetters);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error retrieving unreviewed dead letters");
            return StatusCode(StatusCodes.Status500InternalServerError,
                new ErrorResponse { Message = "Error retrieving dead letters" });
        }
    }

    /// <summary>
    /// Gets dead letters with optional filtering and pagination
    /// </summary>
    /// <remarks>
    /// Route: GET api/deadletters
    /// </remarks>
    /// <param name="page">The page number to retrieve (default 1).</param>
    /// <param name="pageSize">The number of items per page (default 50, max 500).</param>
    /// <param name="status">Optional status filter for dead letters.</param>
    /// <response code="200">Returns the paginated list of dead letters.</response>
    /// <response code="400">If pagination parameters are invalid.</response>
    /// <response code="500">If an error occurs while retrieving the dead letters.</response>
    [HttpGet]
    [ProducesResponseType(typeof(PaginatedResponse<DeadLetter>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetDeadLettersAsync(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        [FromQuery] string? status = null)
    {
        try
        {
            if (page < 1 || pageSize < 1 || pageSize > 500)
                return BadRequest(new ErrorResponse { Message = "Invalid pagination parameters" });

            var deadLetters = await _dlService.GetUnreviewedAsync(1000);

            var result = new PaginatedResponse<DeadLetter>
            {
                Page = page,
                PageSize = pageSize,
                Items = deadLetters.Skip((page - 1) * pageSize).Take(pageSize).ToList(),
                TotalItems = deadLetters.Count
            };

            return Ok(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error retrieving dead letters");
            return StatusCode(StatusCodes.Status500InternalServerError,
                new ErrorResponse { Message = "Error retrieving dead letters" });
        }
    }

    /// <summary>
    /// Gets a specific dead letter entry with full details
    /// </summary>
    /// <remarks>
    /// Route: GET api/deadletters/{id}
    /// </remarks>
    /// <param name="id">The unique identifier of the dead letter.</param>
    /// <response code="200">Returns the dead letter with the specified ID.</response>
    /// <response code="404">If no dead letter is found with the specified ID.</response>
    /// <response code="500">If an error occurs while retrieving the dead letter.</response>
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(DeadLetter), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetDeadLetterAsync(Guid id)
    {
        try
        {
            var deadLetter = await _dlService.GetAsync(id);

            if (deadLetter is null)
                return NotFound();

            return Ok(deadLetter);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error retrieving dead letter {DeadLetterId}", id);
            return StatusCode(StatusCodes.Status500InternalServerError,
                new ErrorResponse { Message = "Error retrieving dead letter" });
        }
    }

    /// <summary>
    /// Reviews a dead letter - marks it as reviewed with notes
    /// </summary>
    /// <remarks>
    /// Route: PUT api/deadletters/{id}/review
    /// </remarks>
    /// <param name="id">The unique identifier of the dead letter to review.</param>
    /// <param name="request">The review request containing notes.</param>
    /// <response code="204">If the dead letter was successfully reviewed.</response>
    /// <response code="400">If the request is null or notes are empty.</response>
    /// <response code="404">If no dead letter is found with the specified ID.</response>
    /// <response code="500">If an error occurs while reviewing the dead letter.</response>
    [HttpPut("{id:guid}/review")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ReviewAsync(Guid id, [FromBody] ReviewDeadLetterRequest request)
    {
        if (request is null || string.IsNullOrEmpty(request.Notes))
            return BadRequest(new ErrorResponse { Message = "Notes are required" });

        try
        {
            await _dlService.ReviewAsync(id, request.Notes);

            _logger.LogInformation("Dead letter reviewed: {DeadLetterId}", id);

            await _notificationService.SendAsync(new Notification
            {
                Title = "Dead Letter Reviewed",
                Message = $"Dead letter {id} has been reviewed",
                Severity = NotificationSeverity.Info
            });

            return NoContent();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error reviewing dead letter {DeadLetterId}", id);
            return StatusCode(StatusCodes.Status500InternalServerError,
                new ErrorResponse { Message = "Error reviewing dead letter" });
        }
    }

    /// <summary>
    /// Requeues a dead letter for retry - moves it back to pending
    /// </summary>
    /// <remarks>
    /// Route: POST api/deadletters/{id}/requeue
    /// </remarks>
    /// <param name="id">The unique identifier of the dead letter to requeue.</param>
    /// <param name="request">The requeue request containing reason.</param>
    /// <response code="204">If the dead letter was successfully requeued.</response>
    /// <response code="400">If the request is null or reason is empty.</response>
    /// <response code="404">If no dead letter is found with the specified ID.</response>
    /// <response code="500">If an error occurs while requeuing the dead letter.</response>
    [HttpPost("{id:guid}/requeue")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RequeueAsync(Guid id, [FromBody] RequeueDeadLetterRequest request)
    {
        if (request is null || string.IsNullOrEmpty(request.Reason))
            return BadRequest(new ErrorResponse { Message = "Reason is required" });

        try
        {
            await _dlService.RequeueAsync(id, request.Reason);

            _logger.LogInformation("Dead letter requeued: {DeadLetterId}", id);

            await _notificationService.SendAsync(new Notification
            {
                Title = "Dead Letter Requeued",
                Message = $"Dead letter {id} has been requeued for retry: {request.Reason}",
                Severity = NotificationSeverity.Warning
            });

            return NoContent();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error requeuing dead letter {DeadLetterId}", id);
            return StatusCode(StatusCodes.Status500InternalServerError,
                new ErrorResponse { Message = "Error requeuing dead letter" });
        }
    }

    /// <summary>
    /// Gets statistics about the dead letter queue
    /// </summary>
    /// <remarks>
    /// Route: GET api/deadletters/statistics
    /// </remarks>
    /// <response code="200">Returns the dead letter queue statistics.</response>
    /// <response code="500">If an error occurs while retrieving the statistics.</response>
    [HttpGet("statistics")]
    [ProducesResponseType(typeof(DeadLetterStatistics), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetStatisticsAsync()
    {
        try
        {
            var unreviewedCount = await _dlService.GetUnreviewedCountAsync();
            var health = await _dlService.GetHealthAsync();

            var stats = new DeadLetterStatistics
            {
                UnreviewedCount = unreviewedCount,
                LastUpdated = DateTime.UtcNow
            };

            return Ok(stats);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error retrieving dead letter statistics");
            return StatusCode(StatusCodes.Status500InternalServerError,
                new ErrorResponse { Message = "Error retrieving statistics" });
        }
    }

    /// <summary>
    /// Permanently deletes a dead letter entry
    /// </summary>
    /// <remarks>
    /// Route: DELETE api/deadletters/{id}
    /// </remarks>
    /// <param name="id">The unique identifier of the dead letter to delete.</param>
    /// <response code="204">If the dead letter was successfully deleted.</response>
    /// <response code="500">If an error occurs while deleting the dead letter.</response>
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> DeleteAsync(Guid id)
    {
        try
        {
            await _dlService.DeleteAsync(id);
            _logger.LogInformation("Dead letter deleted: {DeadLetterId}", id);
            return NoContent();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error deleting dead letter");
            return StatusCode(StatusCodes.Status500InternalServerError,
                new ErrorResponse { Message = "Error deleting dead letter" });
        }
    }

    /// <summary>
    /// Exports dead letters in specified format
    /// </summary>
    /// <remarks>
    /// Route: POST api/deadletters/export
    /// </remarks>
    /// <param name="request">The export request containing format specification.</param>
    /// <response code="200">Returns the exported dead letters as a file download.</response>
    /// <response code="500">If an error occurs while exporting the dead letters.</response>
    [HttpPost("export")]
    [ProducesResponseType(typeof(string), StatusCodes.Status200OK)]
    public async Task<IActionResult> ExportAsync([FromBody] ExportRequest request)
    {
        try
        {
            var format = request.Format.ToLower();
            var deadLetters = await _dlService.GetUnreviewedAsync(10000);

            var content = format switch
            {
                "json" => System.Text.Json.JsonSerializer.Serialize(deadLetters,
                    new System.Text.Json.JsonSerializerOptions { WriteIndented = true }),
                _ => ExportAsCsv(deadLetters)
            };

            var filename = $"deadletters_{DateTime.UtcNow:yyyyMMdd_HHmmss}.{format}";
            return File(System.Text.Encoding.UTF8.GetBytes(content), "application/octet-stream", filename);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error exporting dead letters");
            return StatusCode(StatusCodes.Status500InternalServerError,
                new ErrorResponse { Message = "Error exporting dead letters" });
        }
    }

    /// <summary>
    /// Lists dead letters with optional filtering and pagination
    /// </summary>
    /// <remarks>
    /// Route: GET api/deadletters/list
    /// </remarks>
    /// <param name="page">The page number to retrieve (default 1).</param>
    /// <param name="pageSize">The number of items per page (default 50, max 500).</param>
    /// <param name="topic">Optional topic filter.</param>
    /// <param name="eventTypeName">Optional event type name filter.</param>
    /// <param name="failureReason">Optional failure reason substring filter.</param>
    /// <param name="minAgeDays">Optional minimum age in days (messages older than this).</param>
    /// <param name="maxAgeDays">Optional maximum age in days (messages newer than this).</param>
    /// <response code="200">Returns the paginated list of dead letters.</response>
    /// <response code="400">If pagination parameters are invalid.</response>
    /// <response code="500">If an error occurs while retrieving the dead letters.</response>
    [HttpGet("list")]
    [ProducesResponseType(typeof(PaginatedResponse<DeadLetterDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> ListDeadLettersAsync(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        [FromQuery] string? topic = null,
        [FromQuery] string? eventTypeName = null,
        [FromQuery] string? failureReason = null,
        [FromQuery] int? minAgeDays = null,
        [FromQuery] int? maxAgeDays = null)
    {
        if (page < 1 || pageSize < 1 || pageSize > 500)
            return BadRequest(new ErrorResponse { Message = "Invalid pagination parameters" });

        try
        {
            var filter = new DeadLetterListFilter
            {
                Topic = topic,
                EventTypeName = eventTypeName,
                FailureReason = failureReason,
                MinAgeDays = minAgeDays,
                MaxAgeDays = maxAgeDays
            };

            var result = await _dlService.ListAsync(filter, page, pageSize);
            return Ok(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error listing dead letters");
            return StatusCode(StatusCodes.Status500InternalServerError,
                new ErrorResponse { Message = "Error retrieving dead letters" });
        }
    }

    /// <summary>
    /// Requeues a batch of dead letters for retry
    /// </summary>
    /// <remarks>
    /// Route: POST api/deadletters/batch-requeue
    /// </remarks>
    /// <param name="request">The batch requeue request containing IDs and reason.</param>
    /// <response code="200">Returns the batch requeue result.</response>
    /// <response code="400">If the request is null or IDs are empty/reason is empty.</response>
    /// <response code="500">If an error occurs while batch requeueing the dead letters.</response>
    [HttpPost("batch-requeue")]
    [ProducesResponseType(typeof(DeadLetterBatchRequeueResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> BatchRequeueAsync([FromBody] DeadLetterBatchRequeueRequest request)
    {
        if (request is null || request.DeadLetterIds.Count == 0)
            return BadRequest(new ErrorResponse { Message = "Dead letter IDs are required" });

        if (string.IsNullOrEmpty(request.Reason))
            return BadRequest(new ErrorResponse { Message = "Reason is required" });

        try
        {
            var result = await _dlService.BatchRequeueAsync(request, CancellationToken.None);

            return Ok(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error batch requeueing dead letters");
            return StatusCode(StatusCodes.Status500InternalServerError,
                new ErrorResponse { Message = "Error batch requeueing dead letters" });
        }
    }

    /// <summary>
    /// Purges dead letters older than the configurable retention window
    /// </summary>
    /// <remarks>
    /// Route: POST api/deadletters/purge
    /// </remarks>
    /// <param name="request">The purge request containing retention window configuration.</param>
    /// <response code="200">Returns the purge result.</response>
    /// <response code="400">If the request is invalid.</response>
    /// <response code="500">If an error occurs while purging the dead letters.</response>
    [HttpPost("purge")]
    [ProducesResponseType(typeof(DeadLetterPurgeResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> PurgeAsync([FromBody] DeadLetterPurgeRequest request)
    {
        if (request is null)
            return BadRequest(new ErrorResponse { Message = "Request is required" });

        if (request.MinAgeDays < 1)
            return BadRequest(new ErrorResponse { Message = "MinAgeDays must be at least 1" });

        try
        {
            var result = await _dlService.PurgeAsync(request, CancellationToken.None);

            return Ok(result);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error purging dead letters");
            return StatusCode(StatusCodes.Status500InternalServerError,
                new ErrorResponse { Message = "Error purging dead letters" });
        }
    }

    private static string ExportAsCsv(List<DeadLetter> deadLetters)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("Id,OutboxMessageId,AggregateId,ErrorMessage,MovedToDlqAt,IsReviewed");

        foreach (var dl in deadLetters)
        {
            sb.AppendLine($"{dl.Id},{dl.OutboxMessageId},{dl.AggregateId}," +
                          $"\"{dl.ErrorMessage?.Replace("\"", "\"\"")}\",{dl.MovedToDlqAt:O},{dl.IsReviewed}");
        }

        return sb.ToString();
    }
}

/// <summary>
/// Dead letter queue statistics
/// </summary>
public sealed class DeadLetterStatistics
{
    public int TotalDeadLetters { get; set; }
    public int UnreviewedCount { get; set; }
    public int ReviewedCount { get; set; }
    public Dictionary<string, int> ErrorsByType { get; set; } = new();
    public DateTime? OldestDeadLetter { get; set; }
    public DateTime LastUpdated { get; set; } = DateTime.UtcNow;
}
