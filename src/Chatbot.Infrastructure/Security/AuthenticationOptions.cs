using System.ComponentModel.DataAnnotations;

namespace Chatbot.Infrastructure.Security;

/// <summary>
/// Token issuing and validation settings. The signing key comes from configuration only -
/// there is no default, so a deployment cannot accidentally ship with a known key
///.
/// </summary>
public sealed class JwtOptions
{
    public const string SectionName = "Authentication:Jwt";

    /// <summary>
    /// Symmetric signing key. Must be at least 32 bytes: HMAC-SHA256's security is bounded by
    /// the key length, and a shorter key is rejected at startup rather than silently accepted.
    /// </summary>
    [Required]
    [MinLength(32, ErrorMessage = "The JWT signing key must be at least 32 characters.")]
    public string SigningKey { get; set; } = string.Empty;

    [Required]
    public string Issuer { get; set; } = "chatbot-api";

    [Required]
    public string Audience { get; set; } = "chatbot-client";

    /// <summary>
    /// Token lifetime. Long enough to avoid interrupting a working session, short enough that a
    /// leaked token expires without needing a revocation list.
    /// </summary>
    [Range(5, 60 * 24 * 30)]
    public int LifetimeMinutes { get; set; } = 720;
}
