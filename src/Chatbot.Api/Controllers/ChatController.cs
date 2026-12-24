using Chatbot.Api.Configuration;
using Chatbot.Api.Contracts;
using Chatbot.Application.Chat;
using Chatbot.Application.Conversations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Chatbot.Api.Controllers;

/// <summary>
/// The chat endpoint.
/// </summary>
/// <remarks>
/// This controller does no orchestration: it converts a request into a command, hands it to
/// <see cref="IChatService"/> and maps the result back. Provider selection, retrieval, the
/// offline fallback and citation handling all live in the application layer, where they can be
/// tested without a web host.
/// </remarks>
[ApiController]
[Route("api/chat")]
[Authorize]
[Produces("application/json")]
public sealed class ChatController : ControllerBase
{
    private readonly IChatService _chat;

    public ChatController(IChatService chat)
    {
        _chat = chat;
    }

    /// <summary>Answers one message and appends the turn to a conversation.</summary>
    /// <response code="200">The answer, with its mode, origin and any citations.</response>
    /// <response code="503">Every configured provider failed - including the offline one.</response>
    [HttpPost]
    [EnableRateLimiting(RateLimitingOptions.ChatPolicy)]
    [ProducesResponseType<ChatResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<ChatResponse>> SendAsync(
        [FromBody] SendMessageRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var command = new SendMessageCommand(
            request.Message,
            request.DatasetIds ?? [],
            request.ConversationId,
            request.Mode);

        var result = await _chat.SendAsync(command, cancellationToken).ConfigureAwait(false);

        return Ok(ToResponse(result));
    }

    private static ChatResponse ToResponse(ChatResult result) => new(
        result.ConversationId,
        result.ConversationTitle,
        result.MessageId,
        result.Content,
        result.ModelUsed,
        result.Mode,
        result.Origin,
        result.IsOnline,
        [.. result.Citations.Select(citation => new CitationDto(
            citation.DatasetId,
            citation.DatasetName,
            citation.DocumentId,
            citation.ChunkId,
            citation.SourceFile,
            citation.PageNumber,
            citation.RowNumber,
            citation.SectionTitle,
            citation.Excerpt,
            citation.ToDisplayString()))],
        new RoutingDto(
            result.Routing.Reason.ToString(),
            [.. result.Routing.Candidates.Select(candidate => new ConsideredDatasetDto(
                candidate.DatasetId,
                candidate.DatasetName,
                candidate.Score,
                candidate.Selected,
                candidate.MatchedTerms))]),
        result.CreatedAt,
        result.Suggestions);
}
