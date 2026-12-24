using System.ComponentModel.DataAnnotations;

namespace Chatbot.Api.Configuration;

/// <summary>
/// Cross-origin policy.
/// </summary>
/// <remarks>
/// Origins are an explicit allow-list with no wildcard option. The Angular client is served from
/// a known origin in every environment this application supports, so a wildcard would buy nothing
/// and would silently permit any site to call the API with a user's token attached.
/// </remarks>
public sealed class CorsOptions
{
    public const string SectionName = "Cors";

    /// <summary>Policy name used by the pipeline. Not configurable - it is an internal handle.</summary>
    public const string PolicyName = "chatbot-client";

    /// <summary>
    /// Exact origins permitted to call the API, scheme and port included
    /// (for example <c>http://localhost:4200</c>).
    /// </summary>
    [Required]
    [MinLength(1, ErrorMessage = "At least one allowed origin must be configured.")]
    public IReadOnlyList<string> AllowedOrigins { get; set; } = [];
}

/// <summary>
/// Request-rate limits.
/// </summary>
/// <remarks>
/// Three separate buckets, because the things worth limiting fail in different ways:
/// authentication is the target of credential guessing, chat is the expensive path, and uploads
/// are the path that consumes disk. A single global limit would have to be set loose enough for
/// the busiest of the three and would therefore protect none of them.
/// </remarks>
public sealed class RateLimitingOptions
{
    public const string SectionName = "RateLimiting";

    public const string AuthenticationPolicy = "authentication";
    public const string ChatPolicy = "chat";
    public const string UploadPolicy = "upload";

    /// <summary>Turning this off is intended for tests, which would otherwise trip the limits.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Sign-in and registration attempts per minute, per client address.</summary>
    [Range(1, 1000)]
    public int AuthenticationRequestsPerMinute { get; set; } = 10;

    /// <summary>Chat turns per minute, per user.</summary>
    [Range(1, 1000)]
    public int ChatRequestsPerMinute { get; set; } = 30;

    /// <summary>Uploads per minute, per user.</summary>
    [Range(1, 1000)]
    public int UploadRequestsPerMinute { get; set; } = 10;

    /// <summary>
    /// Requests queued once a limit is reached, rather than rejected immediately. Zero means a
    /// limit is a hard stop - preferable here, because a queued chat request just times out
    /// somewhere less visible.
    /// </summary>
    [Range(0, 100)]
    public int QueueLimit { get; set; }
}

/// <summary>Database startup behaviour.</summary>
public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    /// <summary>
    /// Applies pending migrations during startup.
    /// </summary>
    /// <remarks>
    /// On by default because this is a single-instance personal application and Docker Compose
    /// must work from a clean checkout with one command. It should be turned off wherever more
    /// than one instance can start at once, or wherever schema changes are gated on review -
    /// two instances migrating concurrently is a real failure mode.
    /// </remarks>
    public bool ApplyMigrationsOnStartup { get; set; } = true;

    /// <summary>
    /// How long startup waits for the database to accept connections. A container-hosted
    /// PostgreSQL is routinely not ready the instant the API process starts.
    /// </summary>
    [Range(0, 600)]
    public int StartupTimeoutSeconds { get; set; } = 60;
}
