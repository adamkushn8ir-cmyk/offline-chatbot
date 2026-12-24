using System.ComponentModel.DataAnnotations;
using Chatbot.Application.Conversations;
using Chatbot.Domain.Conversations;

namespace Chatbot.Api.Contracts;

/// <summary>
/// The single error shape every failed request returns.
/// </summary>
/// <remarks>
/// <para>
/// One shape for every failure means the Angular client has exactly one error path to write.
/// <see cref="Code"/> is what the client branches on; <see cref="Message"/> is what it shows.
/// </para>
/// <para>
/// Nothing here is derived from an exception's technical detail. Stack traces, SQL, provider
/// responses and file paths are logged server-side and never serialised into this record
///.
/// </para>
/// </remarks>
/// <param name="Code">Stable machine-readable code from <c>ApplicationErrorCodes</c>.</param>
/// <param name="Message">A message that is safe to display to the user.</param>
/// <param name="Errors">Per-field messages, present only for validation failures.</param>
/// <param name="TraceId">Correlates this response with the server-side log entry.</param>
public sealed record ApiErrorResponse(
    string Code,
    string Message,
    IReadOnlyDictionary<string, string[]>? Errors,
    string TraceId);

/// <summary>Registration payload. The password is never logged, echoed or stored in plain text.</summary>
public sealed record RegisterRequest
{
    [Required]
    [EmailAddress]
    [MaxLength(320)]
    public string Email { get; init; } = string.Empty;

    /// <summary>
    /// Length is validated again in the application layer, which owns the rule. The bound here
    /// only stops an oversized body from reaching the hasher.
    /// </summary>
    [Required]
    [MaxLength(256)]
    public string Password { get; init; } = string.Empty;

    [MaxLength(120)]
    public string? DisplayName { get; init; }
}

/// <summary>Sign-in payload.</summary>
public sealed record LoginRequest
{
    [Required]
    [MaxLength(320)]
    public string Email { get; init; } = string.Empty;

    [Required]
    [MaxLength(256)]
    public string Password { get; init; } = string.Empty;
}

/// <summary>Everything the client needs to hold a session.</summary>
public sealed record AuthenticationResponse(
    Guid UserId,
    string Email,
    string DisplayName,
    string AccessToken,
    DateTimeOffset ExpiresAt);

/// <summary>The signed-in user, for restoring a session from a stored token.</summary>
public sealed record CurrentUserResponse(Guid UserId, string Email, string DisplayName);

/// <summary>
/// One chat turn.
/// </summary>
/// <remarks>
/// <see cref="DatasetIds"/> and <see cref="Mode"/> are requests, not grants. The server
/// intersects the ids with the datasets this user owns and re-derives the mode from what
/// retrieval actually returned, so neither field can widen access or misstate an answer's
/// origin.
/// </remarks>
public sealed record SendMessageRequest
{
    [Required]
    public string Message { get; init; } = string.Empty;

    /// <summary>
    /// Datasets to search, when the user wants to choose. Empty is the ordinary case and means
    /// "work out where to look" - not "answer from general knowledge", which is
    /// <see cref="ChatModePreference.General"/>.
    /// </summary>
    public IReadOnlyCollection<Guid>? DatasetIds { get; init; }

    /// <summary>Continues an existing conversation; absent starts a new one.</summary>
    public Guid? ConversationId { get; init; }

    /// <summary>
    /// What the caller would like to happen. Defaults to <see cref="ChatModePreference.Auto"/>,
    /// because a user should not have to tell the application where their own information lives.
    /// </summary>
    public ChatModePreference Mode { get; init; } = ChatModePreference.Auto;
}

/// <summary>
/// One assistant turn, with everything the UI needs to label it honestly.
/// </summary>
/// <remarks>
/// <see cref="Mode"/>, <see cref="Origin"/> and <see cref="IsOnline"/> describe what actually
/// happened, not what was requested. A request that asked for the online provider and was served
/// offline reports offline here.
/// </remarks>
/// <param name="Citations">
/// One entry per chunk that was genuinely retrieved and included in the prompt. An answer with no
/// retrieved context has an empty list - never a plausible-looking source.
/// </param>
/// <param name="Routing">
/// Which datasets were consulted and why, including the ones weighed and set aside.
/// </param>
public sealed record ChatResponse(
    Guid ConversationId,
    string ConversationTitle,
    Guid MessageId,
    string Content,
    string ModelUsed,
    ChatMode Mode,
    AnswerOrigin Origin,
    bool IsOnline,
    IReadOnlyList<CitationDto> Citations,
    RoutingDto Routing,
    DateTimeOffset CreatedAt,
    IReadOnlyList<string> Suggestions);

/// <summary>
/// How the search scope was arrived at.
/// </summary>
/// <remarks>
/// Reported on every answer, including the ones that searched nothing. A user whose question went
/// to the wrong file - or to no file - can only correct it if they can see what was considered;
/// without this the application either looks omniscient or looks broken, and it is neither.
/// </remarks>
/// <param name="Reason">Why the scope is what it is, as a stable name the UI can switch on.</param>
/// <param name="Considered">
/// Every dataset weighed, best match first, whether or not it was chosen.
/// </param>
public sealed record RoutingDto(string Reason, IReadOnlyList<ConsideredDatasetDto> Considered);

/// <param name="Score">Roughly the share of the question this dataset accounted for, 0 to 1.</param>
/// <param name="MatchedTerms">
/// The words from the question this dataset recognised, in the words the user typed.
/// </param>
public sealed record ConsideredDatasetDto(
    Guid DatasetId,
    string DatasetName,
    double Score,
    bool Selected,
    IReadOnlyList<string> MatchedTerms);

/// <summary>New title for a conversation.</summary>
public sealed record RenameConversationRequest
{
    [Required]
    [MaxLength(120)]
    public string Title { get; init; } = string.Empty;
}

/// <summary>New display name and description for a dataset.</summary>
public sealed record UpdateDatasetRequest
{
    [Required]
    [MaxLength(120)]
    public string Name { get; init; } = string.Empty;

    [MaxLength(500)]
    public string? Description { get; init; }
}

/// <summary>
/// What the client needs to configure itself: connectivity, upload limits and supported formats.
/// </summary>
/// <remarks>
/// Deliberately free of anything sensitive. No API key, no model endpoint, no connection string -
/// only facts the UI needs to render honestly.
/// </remarks>
/// <param name="IsOnline">
/// Whether the online provider can serve a request right now. This is the flag the UI's
/// online/offline indicator should follow. False is a normal operating state, not a fault
///.
/// </param>
/// <param name="InternetReachable">
/// Whether the connectivity probe succeeded. Reported separately because the two can differ:
/// internet up but <see cref="IsOnline"/> false means no online provider is configured or it is
/// switched off - a deployment choice, and worth distinguishing from a dropped connection.
/// </param>
/// <param name="SupportedFileExtensions">Extensions with a registered importer.</param>
/// <param name="MaxUploadSizeInBytes">Server-enforced upload ceiling.</param>
/// <param name="MaxMessageLength">Server-enforced message ceiling.</param>
public sealed record SystemStatusResponse(
    bool IsOnline,
    bool InternetReachable,
    IReadOnlyList<string> SupportedFileExtensions,
    long MaxUploadSizeInBytes,
    int MaxMessageLength);

/// <summary>Liveness and readiness payload for <c>/api/system/health</c>.</summary>
/// <param name="Status">"healthy" or "degraded".</param>
/// <param name="Database">Whether the database answered a round-trip.</param>
/// <param name="IsOnline">Whether the internet is currently reachable.</param>
public sealed record HealthResponse(string Status, bool Database, bool IsOnline);
