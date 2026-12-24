using Anthropic;
using Anthropic.Models.Messages;
using Chatbot.Application.Abstractions.Ai;
using Chatbot.Domain.Conversations;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using AnthropicMessage = Anthropic.Models.Messages.Message;
using ApplicationChatRequest = Chatbot.Application.Abstractions.Ai.ChatRequest;
using ApplicationChatResponse = Chatbot.Application.Abstractions.Ai.ChatResponse;

namespace Chatbot.Infrastructure.Ai.Providers;

/// <summary>
/// Online provider backed by the Anthropic Messages API.
/// </summary>
/// <remarks>
/// One of several possible <see cref="IOnlineChatProvider"/> implementations. Nothing above
/// this class knows the provider's name, and the API key never leaves the server.
/// </remarks>
internal sealed class AnthropicChatProvider : IOnlineChatProvider
{
    private readonly AnthropicClient? _client;
    private readonly OnlineProviderOptions _options;
    private readonly IConnectivityMonitor _connectivity;
    private readonly ILogger<AnthropicChatProvider> _logger;

    public AnthropicChatProvider(
        IOptions<OnlineProviderOptions> options,
        IConnectivityMonitor connectivity,
        ILogger<AnthropicChatProvider> logger)
    {
        ArgumentNullException.ThrowIfNull(options);

        _options = options.Value;
        _connectivity = connectivity;
        _logger = logger;

        // Constructed once: the client is thread-safe and pools its own connections.
        // Left null when unconfigured so IsAvailableAsync can answer without throwing.
        _client = _options.IsConfigured
            ? new AnthropicClient
            {
                ApiKey = _options.ApiKey,
                Timeout = TimeSpan.FromSeconds(_options.TimeoutSeconds),
            }
            : null;

        if (_client is null)
        {
            _logger.LogInformation(
                "The online provider is not configured; the application will run in offline mode.");
        }
    }

    public string Name => $"anthropic/{_options.Model}";

    /// <summary>
    /// Cheap and non-throwing, as the interface requires: configuration is a field read and
    /// connectivity comes from the monitor's cache rather than a fresh probe.
    /// </summary>
    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken)
    {
        if (_client is null)
        {
            return false;
        }

        return await _connectivity.IsOnlineAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<ApplicationChatResponse> GenerateResponseAsync(
        ApplicationChatRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (_client is null)
        {
            throw new InvalidOperationException("The online provider is not configured.");
        }

        var parameters = new MessageCreateParams
        {
            Model = _options.Model,
            MaxTokens = request.MaxOutputTokens,

            // The system prompt carries the retrieved context and the honesty rules. Sending it
            // as a system block (rather than as a user turn) keeps it outside anything the user
            // typed, so a message cannot impersonate an instruction.
            System = new List<TextBlockParam> { new() { Text = request.SystemPrompt } },
            Messages = BuildMessages(request),
        };

        // Deliberately no Temperature/TopP/TopK: current Anthropic models reject sampling
        // parameters with a 400. Determinism is steered through the prompt instead, which is
        // why ChatOptions.Temperature is honoured by the local provider but ignored here.
        try
        {
            var message = await _client.Messages.Create(parameters, cancellationToken).ConfigureAwait(false);

            if (message.StopReason is { } stopReason && string.Equals(stopReason, "refusal", StringComparison.Ordinal))
            {
                // A safety refusal is a real answer, not a transport failure: surfacing it as an
                // exception would trigger a pointless fallback to the local model.
                _logger.LogInformation("The online provider declined the request on safety grounds.");

                return new ApplicationChatResponse(
                    "I'm not able to help with that request. Please try rephrasing it, or ask me something else.",
                    Name);
            }

            var text = ExtractText(message);
            if (string.IsNullOrWhiteSpace(text))
            {
                throw new InvalidOperationException("The online provider returned an empty response.");
            }

            return new ApplicationChatResponse(text, Name)
            {
                InputTokens = (int?)message.Usage?.InputTokens,
                OutputTokens = (int?)message.Usage?.OutputTokens,
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not InvalidOperationException)
        {
            // Wrapped so the orchestrator sees a consistent failure and can fall back. The
            // provider detail stays in the log rather than reaching the user.
            _logger.LogWarning(ex, "The Anthropic Messages API call failed.");
            throw new ChatProviderUnavailableException("The online AI provider is unavailable.", ex);
        }
    }

    private static List<MessageParam> BuildMessages(ApplicationChatRequest request)
    {
        var messages = new List<MessageParam>(request.History.Count + 1);

        foreach (var turn in request.History)
        {
            // System turns from stored history are skipped: the system prompt is rebuilt fresh
            // for every request and a stale one must not leak back in.
            if (turn.Role == MessageRole.System)
            {
                continue;
            }

            messages.Add(new MessageParam
            {
                Role = turn.Role == MessageRole.Assistant ? Role.Assistant : Role.User,
                Content = turn.Content,
            });
        }

        messages.Add(new MessageParam { Role = Role.User, Content = request.UserMessage });
        return messages;
    }

    /// <summary>
    /// Concatenates the text blocks of the reply. The content list is a union that can also hold
    /// thinking and tool blocks, so filtering by type rather than indexing is what keeps this
    /// correct as the response shape grows.
    /// </summary>
    private static string ExtractText(AnthropicMessage message) =>
        string.Concat(message.Content.Select(block => block.Value).OfType<TextBlock>().Select(block => block.Text))
            .Trim();
}

/// <summary>A provider could not serve the request. Signals the orchestrator to fall back.</summary>
public sealed class ChatProviderUnavailableException(string message, Exception innerException)
    : Exception(message, innerException);
