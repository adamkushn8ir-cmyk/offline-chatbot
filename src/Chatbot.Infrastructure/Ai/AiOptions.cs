using System.ComponentModel.DataAnnotations;

namespace Chatbot.Infrastructure.Ai;

/// <summary>
/// Online provider configuration. The API key is read from configuration (environment
/// variable or user secrets) and never leaves the server.
/// </summary>
public sealed class OnlineProviderOptions
{
    public const string SectionName = "Ai:Online";

    /// <summary>When false, the online provider is never selected even if the network is up.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Anthropic API key. Empty disables the provider rather than failing at startup.</summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>Model identifier. See docs/ARCHITECTURE.md for the current default.</summary>
    [Required]
    public string Model { get; set; } = "claude-opus-5";

    [Range(1, 600)]
    public int TimeoutSeconds { get; set; } = 120;

    public bool IsConfigured => Enabled && !string.IsNullOrWhiteSpace(ApiKey);
}

/// <summary>
/// Local model configuration.
/// </summary>
/// <remarks>
/// Targets any server exposing an OpenAI-compatible <c>/v1/chat/completions</c> endpoint -
/// llama.cpp's server, Ollama, LM Studio and vLLM all do. That is what makes the local model
/// a configuration choice rather than a code change.
/// </remarks>
public sealed class LocalModelOptions
{
    public const string SectionName = "Ai:Local";

    /// <summary>When false, only the built-in extractive responder is available offline.</summary>
    public bool Enabled { get; set; }

    /// <summary>Base address of the local inference server, e.g. <c>http://localhost:11434/v1</c>.</summary>
    public string BaseUrl { get; set; } = "http://localhost:11434/v1";

    /// <summary>Model name as the local server knows it, e.g. <c>llama3.1:8b</c>.</summary>
    public string Model { get; set; } = "llama3.1:8b";

    /// <summary>Some local servers require a token even though they run locally.</summary>
    public string? ApiKey { get; set; }

    [Range(1, 600)]
    public int TimeoutSeconds { get; set; } = 180;

    /// <summary>How long a successful or failed availability probe is trusted before re-probing.</summary>
    [Range(1, 3600)]
    public int AvailabilityCacheSeconds { get; set; } = 30;
}

/// <summary>Connectivity probe configuration.</summary>
public sealed class ConnectivityOptions
{
    public const string SectionName = "Ai:Connectivity";

    /// <summary>
    /// Endpoint used to decide whether the internet is reachable. Defaults to the online
    /// provider's own host, because that is the connectivity that actually matters here.
    /// </summary>
    public string ProbeUrl { get; set; } = "https://api.anthropic.com/v1/models";

    [Range(1, 60)]
    public int TimeoutSeconds { get; set; } = 5;

    /// <summary>How long a probe result is trusted. Short enough to notice a change, long enough not to probe per request.</summary>
    [Range(1, 3600)]
    public int CacheSeconds { get; set; } = 20;
}
