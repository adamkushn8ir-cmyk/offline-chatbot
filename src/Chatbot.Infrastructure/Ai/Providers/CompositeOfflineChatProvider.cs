using Chatbot.Application.Abstractions.Ai;
using Microsoft.Extensions.Logging;

namespace Chatbot.Infrastructure.Ai.Providers;

/// <summary>
/// The offline provider the rest of the application sees: a configured local model when one is
/// reachable, and the extractive responder when it is not.
/// </summary>
/// <remarks>
/// This is what lets <see cref="ExtractiveOfflineChatProvider"/> act as a floor without the
/// orchestrator knowing there is more than one offline provider. It also means a local model
/// that dies mid-request degrades to excerpts rather than to an error.
/// </remarks>
internal sealed class CompositeOfflineChatProvider : IOfflineChatProvider
{
    private readonly LocalModelChatProvider _localModel;
    private readonly ExtractiveOfflineChatProvider _extractive;
    private readonly ILogger<CompositeOfflineChatProvider> _logger;

    public CompositeOfflineChatProvider(
        LocalModelChatProvider localModel,
        ExtractiveOfflineChatProvider extractive,
        ILogger<CompositeOfflineChatProvider> logger)
    {
        _localModel = localModel;
        _extractive = extractive;
        _logger = logger;
    }

    /// <summary>
    /// Identifies the composite, not the provider that will serve any particular request - which
    /// one that is cannot be known until the call is attempted. The message's stored
    /// <c>ModelUsed</c> comes from the response, so it always names the provider that really
    /// answered.
    /// </summary>
    public string Name => "local/composite";

    /// <summary>Always true - the extractive responder needs nothing to run.</summary>
    public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);

    public async Task<ChatResponse> GenerateResponseAsync(ChatRequest request, CancellationToken cancellationToken)
    {
        if (await _localModel.IsAvailableAsync(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                return await _localModel.GenerateResponseAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "The local model failed; answering from retrieved passages instead.");
            }
        }

        return await _extractive.GenerateResponseAsync(request, cancellationToken).ConfigureAwait(false);
    }
}
