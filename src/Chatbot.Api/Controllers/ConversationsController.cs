using Chatbot.Api.Contracts;
using Chatbot.Application.Conversations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Chatbot.Api.Controllers;

/// <summary>
/// Conversation history.
/// </summary>
/// <remarks>
/// Every method here is scoped to the signed-in user inside the application service. No route
/// takes a user id, and supplying another user's conversation id returns 404 rather than 403 -
/// confirming that an id exists is itself a disclosure.
/// </remarks>
[ApiController]
[Route("api/conversations")]
[Authorize]
[Produces("application/json")]
public sealed class ConversationsController : ControllerBase
{
    /// <summary>Upper bound on page size, so a client cannot ask for the whole table.</summary>
    private const int MaximumPageSize = 100;

    private const int DefaultPageSize = 25;

    private readonly IConversationService _conversations;

    public ConversationsController(IConversationService conversations)
    {
        _conversations = conversations;
    }

    /// <summary>Lists the user's conversations, most recently updated first.</summary>
    [HttpGet]
    [ProducesResponseType<PagedResult<ConversationListItemDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<ConversationListItemDto>>> ListAsync(
        [FromQuery] int skip = 0,
        [FromQuery] int take = DefaultPageSize,
        CancellationToken cancellationToken = default)
    {
        // Clamped rather than rejected: a client sending take=1000 wants a big page, and
        // silently capping it is friendlier than a 400 while still bounding the query.
        var boundedSkip = Math.Max(0, skip);
        var boundedTake = Math.Clamp(take, 1, MaximumPageSize);

        var result = await _conversations
            .ListAsync(boundedSkip, boundedTake, cancellationToken)
            .ConfigureAwait(false);

        return Ok(result);
    }

    /// <summary>Returns one conversation with its full message history and citations.</summary>
    [HttpGet("{conversationId:guid}")]
    [ProducesResponseType<ConversationDetailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ConversationDetailDto>> GetAsync(
        Guid conversationId,
        CancellationToken cancellationToken)
    {
        var conversation = await _conversations
            .GetAsync(conversationId, cancellationToken)
            .ConfigureAwait(false);

        return Ok(conversation);
    }

    /// <summary>Renames a conversation.</summary>
    [HttpPut("{conversationId:guid}")]
    [ProducesResponseType<ConversationListItemDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ConversationListItemDto>> RenameAsync(
        Guid conversationId,
        [FromBody] RenameConversationRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var conversation = await _conversations
            .RenameAsync(conversationId, request.Title, cancellationToken)
            .ConfigureAwait(false);

        return Ok(conversation);
    }

    /// <summary>Deletes a conversation and its messages.</summary>
    [HttpDelete("{conversationId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteAsync(Guid conversationId, CancellationToken cancellationToken)
    {
        await _conversations.DeleteAsync(conversationId, cancellationToken).ConfigureAwait(false);

        return NoContent();
    }
}
