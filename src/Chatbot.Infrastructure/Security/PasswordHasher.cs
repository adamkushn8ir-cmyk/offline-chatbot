using System.Security.Cryptography;
using Chatbot.Application.Abstractions.Security;
using Chatbot.Domain.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using ApplicationPasswordHasher = Chatbot.Application.Abstractions.Security.IPasswordHasher;

namespace Chatbot.Infrastructure.Security;

/// <summary>
/// Password hashing built on ASP.NET Core Identity's hasher: PBKDF2-HMAC-SHA512 with a random
/// per-password salt and a high iteration count, with the parameters embedded in the hash.
/// </summary>
/// <remarks>
/// Deliberately not hand-rolled. The stored format carries its own version marker, so raising
/// the iteration count later is a configuration change and existing hashes keep verifying -
/// <see cref="PasswordVerificationOutcome.SuccessRehashNeeded"/> is how a user's stored hash
/// gets upgraded on their next successful sign-in.
/// </remarks>
internal sealed class IdentityPasswordHasher : ApplicationPasswordHasher
{
    private readonly PasswordHasher<User> _hasher;

    /// <summary>
    /// A hash of a random value, created once per process, used to spend realistic effort when
    /// verifying an unregistered email. It corresponds to no real password and is never stored.
    /// </summary>
    private readonly string _decoyHash;

    public IdentityPasswordHasher(IOptions<PasswordHasherOptions> options)
    {
        _hasher = new PasswordHasher<User>(options);
        _decoyHash = _hasher.HashPassword(DecoyUser, Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
    }

    public string Hash(string password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        return _hasher.HashPassword(DecoyUser, password);
    }

    public PasswordVerificationOutcome Verify(string hash, string password)
    {
        if (string.IsNullOrWhiteSpace(hash) || string.IsNullOrEmpty(password))
        {
            return PasswordVerificationOutcome.Failed;
        }

        // A malformed stored hash is a data problem, not a caller problem: treat it as a failed
        // verification so a corrupted row cannot turn a sign-in attempt into a 500.
        try
        {
            return _hasher.VerifyHashedPassword(DecoyUser, hash, password) switch
            {
                PasswordVerificationResult.Success => PasswordVerificationOutcome.Success,
                PasswordVerificationResult.SuccessRehashNeeded => PasswordVerificationOutcome.SuccessRehashNeeded,
                _ => PasswordVerificationOutcome.Failed,
            };
        }
        catch (FormatException)
        {
            return PasswordVerificationOutcome.Failed;
        }
    }

    public void SpendVerificationEffort(string password)
    {
        if (string.IsNullOrEmpty(password))
        {
            return;
        }

        // Same algorithm and cost as a real verification, so response timing does not reveal
        // whether the email address is registered.
        _ = _hasher.VerifyHashedPassword(DecoyUser, _decoyHash, password);
    }

    /// <summary>
    /// Identity's hasher takes a user for interface reasons but never reads it, so one throwaway
    /// instance is shared rather than materialising a real user just to hash a string.
    /// </summary>
    private static readonly User DecoyUser = User.Register(
        Guid.CreateVersion7(),
        "hasher@localhost",
        "hasher",
        "unused",
        DateTimeOffset.UnixEpoch);
}
