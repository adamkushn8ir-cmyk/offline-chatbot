using Chatbot.Domain.Conversations;

namespace Chatbot.Application.Abstractions.Ai;

/// <summary>One turn handed to a chat provider.</summary>
public sealed record ChatTurn(MessageRole Role, string Content);

/// <summary>
/// A fully assembled request for a chat provider.
/// </summary>
/// <remarks>
/// Retrieval and prompt assembly happen before this record is built, so a provider never
/// sees a dataset id and cannot widen the search itself. The client-facing shape
/// is <see cref="Chat.SendMessageCommand"/>.
/// </remarks>
public sealed record ChatRequest
{
    public required string SystemPrompt { get; init; }

    /// <summary>Prior turns, oldest first. Excludes the message being answered.</summary>
    public required IReadOnlyList<ChatTurn> History { get; init; }

    /// <summary>The user message to answer.</summary>
    public required string UserMessage { get; init; }

    /// <summary>Mode the orchestrator resolved; providers use it for wording, never for authorisation.</summary>
    public required ChatMode Mode { get; init; }

    /// <summary>
    /// The retrieved context, also embedded in <see cref="SystemPrompt"/>. Exposed separately so
    /// a provider that answers purely by extraction can work with the passages directly instead
    /// of parsing them back out of the prompt.
    /// </summary>
    public string? GroundingContext { get; init; }

    public int MaxOutputTokens { get; init; } = 1024;

    public double Temperature { get; init; } = 0.2;
}

/// <summary>A provider's reply. Citations are attached by the orchestrator, not the provider.</summary>
public sealed record ChatResponse(string Content, string ModelUsed)
{
    /// <summary>Provider-reported token usage where available; null when the provider does not report it.</summary>
    public int? InputTokens { get; init; }

    public int? OutputTokens { get; init; }

    /// <summary>
    /// Set by providers that answer purely from the supplied context and contribute no
    /// knowledge of their own. It lets the orchestrator label the answer as coming from the
    /// user's data alone rather than from data plus general knowledge.
    /// </summary>
    public bool IsStrictlyGrounded { get; init; }
}

/// <summary>
/// Generates chat replies. Implementations are interchangeable and are selected at runtime
/// by <see cref="IChatProviderSelector"/>.
/// </summary>
public interface IChatProvider
{
    /// <summary>Stable identifier used in logs and stored on the message as <c>ModelUsed</c>.</summary>
    string Name { get; }

    /// <summary>
    /// Whether the provider can serve a request right now. Must be cheap and must not throw;
    /// implementations cache their probe result.
    /// </summary>
    Task<bool> IsAvailableAsync(CancellationToken cancellationToken);

    Task<ChatResponse> GenerateResponseAsync(ChatRequest request, CancellationToken cancellationToken);
}

/// <summary>A provider that requires internet access.</summary>
public interface IOnlineChatProvider : IChatProvider;

/// <summary>
/// A provider that runs entirely on the local machine.
/// The concrete local model is configuration, not code.
/// </summary>
public interface IOfflineChatProvider : IChatProvider;

/// <summary>Picks the provider to serve a request, preferring online when it is genuinely reachable.</summary>
public interface IChatProviderSelector
{
    Task<ChatProviderSelection> SelectAsync(CancellationToken cancellationToken);
}

/// <param name="Provider">The provider to use.</param>
/// <param name="IsOnline">
/// True when the selected provider has internet access. The orchestrator uses this to decide
/// whether the answer may claim knowledge of current external information.
/// </param>
public sealed record ChatProviderSelection(IChatProvider Provider, bool IsOnline);
