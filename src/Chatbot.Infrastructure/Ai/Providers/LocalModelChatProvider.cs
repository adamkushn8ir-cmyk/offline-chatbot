using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Chatbot.Application.Abstractions.Ai;
using Chatbot.Domain.Conversations;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Chatbot.Infrastructure.Ai.Providers;

/// <summary>
/// Local model provider that talks to any inference server exposing an OpenAI-compatible
/// <c>/chat/completions</c> endpoint - llama.cpp's server, Ollama, LM Studio, vLLM
///.
/// </summary>
/// <remarks>
/// Targeting that de-facto standard rather than one engine's native protocol is what makes the
/// local model swappable by configuration alone. Supporting a different runtime means adding a
/// class next to this one, not editing anything above it.
/// All traffic goes to the configured host, so a purely offline question makes no network
/// request beyond the local machine.
/// </remarks>
internal sealed class LocalModelChatProvider : IOfflineChatProvider, IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly LocalModelOptions _options;
    private readonly ILogger<LocalModelChatProvider> _logger;

    /// <summary>
    /// Cached availability. Probing the local server on every request would add a round trip to
    /// each message, and a model server's reachability changes rarely.
    /// </summary>
    private bool _lastProbeResult;
    private DateTimeOffset _lastProbedAt = DateTimeOffset.MinValue;
    private readonly SemaphoreSlim _probeLock = new(1, 1);

    public LocalModelChatProvider(
        HttpClient httpClient,
        IOptions<LocalModelOptions> options,
        ILogger<LocalModelChatProvider> logger)
    {
        ArgumentNullException.ThrowIfNull(options);

        _httpClient = httpClient;
        _options = options.Value;
        _logger = logger;
    }

    public string Name => $"local/{_options.Model}";

    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken)
    {
        if (!_options.Enabled)
        {
            return false;
        }

        var cacheWindow = TimeSpan.FromSeconds(_options.AvailabilityCacheSeconds);
        if (DateTimeOffset.UtcNow - _lastProbedAt < cacheWindow)
        {
            return _lastProbeResult;
        }

        await _probeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Re-check inside the lock: several requests can queue behind one probe.
            if (DateTimeOffset.UtcNow - _lastProbedAt < cacheWindow)
            {
                return _lastProbeResult;
            }

            _lastProbeResult = await ProbeAsync(cancellationToken).ConfigureAwait(false);
            _lastProbedAt = DateTimeOffset.UtcNow;
            return _lastProbeResult;
        }
        finally
        {
            _probeLock.Release();
        }
    }

    public void Dispose() => _probeLock.Dispose();

    /// <summary>Lists models on the local server: cheap, and it proves the server can serve.</summary>
    private async Task<bool> ProbeAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _httpClient.GetAsync(new Uri("models", UriKind.Relative), cancellationToken)
                .ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Must not throw, per IChatProvider. An unreachable local server is a normal state.
            _logger.LogDebug(ex, "The local model server at {BaseUrl} did not respond to a probe.", _options.BaseUrl);
            return false;
        }
    }

    public async Task<ChatResponse> GenerateResponseAsync(ChatRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var messages = new List<OpenAiMessage>(request.History.Count + 2)
        {
            new("system", request.SystemPrompt),
        };

        foreach (var turn in request.History)
        {
            if (turn.Role == MessageRole.System)
            {
                continue;
            }

            messages.Add(new OpenAiMessage(turn.Role == MessageRole.Assistant ? "assistant" : "user", turn.Content));
        }

        messages.Add(new OpenAiMessage("user", request.UserMessage));

        var payload = new OpenAiChatCompletionRequest(
            _options.Model,
            messages,
            request.MaxOutputTokens,
            request.Temperature,
            Stream: false);

        try
        {
            using var response = await _httpClient
                .PostAsJsonAsync(new Uri("chat/completions", UriKind.Relative), payload, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                throw new ChatProviderUnavailableException(
                    "The local AI model is unavailable.",
                    new HttpRequestException($"The local model server returned {(int)response.StatusCode}."));
            }

            var completion = await response.Content
                .ReadFromJsonAsync<OpenAiChatCompletionResponse>(cancellationToken)
                .ConfigureAwait(false);

            var choices = completion?.Choices;
            var content = choices is { Count: > 0 } ? choices[0].Message?.Content?.Trim() : null;
            if (string.IsNullOrWhiteSpace(content))
            {
                throw new ChatProviderUnavailableException(
                    "The local AI model returned an empty response.",
                    new InvalidOperationException("Empty completion."));
            }

            return new ChatResponse(content, Name)
            {
                InputTokens = completion?.Usage?.PromptTokens,
                OutputTokens = completion?.Usage?.CompletionTokens,
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not ChatProviderUnavailableException)
        {
            _logger.LogWarning(ex, "The local model call failed.");
            throw new ChatProviderUnavailableException("The local AI model is unavailable.", ex);
        }
    }

    // Minimal projections of the OpenAI chat-completions contract - only the fields actually
    // read. Extra fields returned by any given server are ignored by the deserialiser.
    private sealed record OpenAiChatCompletionRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("messages")] IReadOnlyList<OpenAiMessage> Messages,
        [property: JsonPropertyName("max_tokens")] int MaxTokens,
        [property: JsonPropertyName("temperature")] double Temperature,
        [property: JsonPropertyName("stream")] bool Stream);

    private sealed record OpenAiMessage(
        [property: JsonPropertyName("role")] string Role,
        [property: JsonPropertyName("content")] string Content);

    private sealed record OpenAiChatCompletionResponse(
        [property: JsonPropertyName("choices")] IReadOnlyList<OpenAiChoice>? Choices,
        [property: JsonPropertyName("usage")] OpenAiUsage? Usage);

    private sealed record OpenAiChoice([property: JsonPropertyName("message")] OpenAiMessage? Message);

    private sealed record OpenAiUsage(
        [property: JsonPropertyName("prompt_tokens")] int? PromptTokens,
        [property: JsonPropertyName("completion_tokens")] int? CompletionTokens);
}
