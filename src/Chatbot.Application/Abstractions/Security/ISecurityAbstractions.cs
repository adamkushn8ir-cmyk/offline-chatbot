using Chatbot.Domain.Users;

namespace Chatbot.Application.Abstractions.Security;

/// <summary>
/// One-way password hashing. The algorithm lives in Infrastructure so it can be upgraded
/// without touching application code.
/// </summary>
public interface IPasswordHasher
{
    string Hash(string password);

    PasswordVerificationOutcome Verify(string hash, string password);

    /// <summary>
    /// Performs a verification against a throwaway hash with the same cost parameters, so that
    /// signing in with an unregistered email takes as long as signing in with a wrong password.
    /// Without this, response timing reveals which addresses have accounts.
    /// </summary>
    void SpendVerificationEffort(string password);
}

public enum PasswordVerificationOutcome
{
    Failed = 0,
    Success = 1,

    /// <summary>Correct password, but stored with outdated parameters - rehash and persist.</summary>
    SuccessRehashNeeded = 2,
}

/// <summary>Issues the bearer token the Angular client sends on subsequent requests.</summary>
public interface IAccessTokenIssuer
{
    AccessToken Issue(User user);
}

public sealed record AccessToken(string Value, DateTimeOffset ExpiresAt);
