using Chatbot.Application.Abstractions.Ai;
using Microsoft.Extensions.Logging;

namespace Chatbot.Infrastructure.Ai;

/// <summary>
/// Chooses the provider for a request: online when it is genuinely reachable, local otherwise
///.
/// </summary>
/// <remarks>
/// Selection is a preference, not a guarantee - connectivity can vanish between this decision
/// and the call. The orchestrator therefore also handles a mid-flight failure by retrying on the
/// offline provider, and the mode recorded on the message reflects what actually served it.
/// </remarks>
internal sealed class ChatProviderSelector : IChatProviderSelector
{
    private readonly IOnlineChatProvider _online;
    private readonly IOfflineChatProvider _offline;
    private readonly ILogger<ChatProviderSelector> _logger;

    public ChatProviderSelector(
        IOnlineChatProvider online,
        IOfflineChatProvider offline,
        ILogger<ChatProviderSelector> logger)
    {
        _online = online;
        _offline = offline;
        _logger = logger;
    }

    public async Task<ChatProviderSelection> SelectAsync(CancellationToken cancellationToken)
    {
        if (await _online.IsAvailableAsync(cancellationToken).ConfigureAwait(false))
        {
            return new ChatProviderSelection(_online, IsOnline: true);
        }

        _logger.LogDebug("The online provider is unavailable; using the local provider.");
        return new ChatProviderSelection(_offline, IsOnline: false);
    }
}
