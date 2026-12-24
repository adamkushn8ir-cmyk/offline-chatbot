using Chatbot.Domain.Common;

namespace Chatbot.Domain.Users;

/// <summary>
/// Owner of conversations and datasets. Every user-owned query in the system is
/// scoped by <see cref="Entity.Id"/> so that one user can never read another's data
///.
/// </summary>
public sealed class User : Entity
{
    // EF Core materialisation constructor.
    private User(Guid id, string email, string displayName, string passwordHash, DateTimeOffset createdAt)
        : base(id)
    {
        Email = email;
        DisplayName = displayName;
        PasswordHash = passwordHash;
        CreatedAt = createdAt;
    }

    /// <summary>Normalised (lower-cased, trimmed) email. Unique across the system.</summary>
    public string Email { get; private set; }

    public string DisplayName { get; private set; }

    /// <summary>Opaque hash produced by the configured password hasher. Never logged, never returned by the API.</summary>
    public string PasswordHash { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? LastLoginAt { get; private set; }

    public static User Register(Guid id, string email, string displayName, string passwordHash, DateTimeOffset utcNow)
    {
        var normalisedEmail = NormaliseEmail(email);

        if (string.IsNullOrWhiteSpace(passwordHash))
        {
            throw new DomainException(DomainErrorCodes.InvalidEmail, "A password hash is required to register a user.");
        }

        var name = string.IsNullOrWhiteSpace(displayName)
            ? normalisedEmail.Split('@')[0]
            : displayName.Trim();

        return new User(id, normalisedEmail, name, passwordHash, utcNow);
    }

    public void RecordLogin(DateTimeOffset utcNow) => LastLoginAt = utcNow;

    public void ChangePasswordHash(string passwordHash)
    {
        if (string.IsNullOrWhiteSpace(passwordHash))
        {
            throw new DomainException(DomainErrorCodes.InvalidEmail, "A password hash is required.");
        }

        PasswordHash = passwordHash;
    }

    /// <summary>
    /// Email addresses are compared case-insensitively, so the normalised form is what we
    /// persist and index. Doing this in the domain keeps lookup and registration consistent.
    /// </summary>
    public static string NormaliseEmail(string email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            throw new DomainException(DomainErrorCodes.InvalidEmail, "Email address is required.");
        }

        var trimmed = email.Trim().ToLowerInvariant();

        // Deliberately minimal: full RFC 5322 validation belongs in the validation layer.
        var atIndex = trimmed.IndexOf('@', StringComparison.Ordinal);
        if (atIndex <= 0 || atIndex == trimmed.Length - 1 || trimmed.Contains(' ', StringComparison.Ordinal))
        {
            throw new DomainException(DomainErrorCodes.InvalidEmail, "Email address is not valid.");
        }

        return trimmed;
    }
}
