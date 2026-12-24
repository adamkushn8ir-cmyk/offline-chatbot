using Chatbot.Application.Abstractions.Persistence;
using Chatbot.Application.Abstractions.Security;
using Chatbot.Application.Common;
using Chatbot.Domain.Common;
using Chatbot.Domain.Users;
using Microsoft.Extensions.Logging;

namespace Chatbot.Application.Authentication;

public sealed record RegisterCommand(string Email, string Password, string? DisplayName);

public sealed record LoginCommand(string Email, string Password);

public sealed record AuthenticationResult(
    Guid UserId,
    string Email,
    string DisplayName,
    string AccessToken,
    DateTimeOffset ExpiresAt);

public sealed record CurrentUserDto(Guid UserId, string Email, string DisplayName);

public interface IAuthenticationService
{
    Task<AuthenticationResult> RegisterAsync(RegisterCommand command, CancellationToken cancellationToken);

    Task<AuthenticationResult> LoginAsync(LoginCommand command, CancellationToken cancellationToken);

    Task<CurrentUserDto> GetCurrentAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Registration and sign-in. The isolation guarantees rest on this being
/// the only place a user identity is established.
/// </summary>
public sealed class AuthenticationService : IAuthenticationService
{
    /// <summary>
    /// Long enough to resist offline guessing, short enough not to push people towards reuse.
    /// Length is the only rule: composition rules measurably push users to weaker passwords.
    /// </summary>
    private const int MinimumPasswordLength = 12;

    private const int MaximumPasswordLength = 256;

    private readonly IUserRepository _users;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IAccessTokenIssuer _tokenIssuer;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUserAccessor _currentUser;
    private readonly IClock _clock;
    private readonly ILogger<AuthenticationService> _logger;

    public AuthenticationService(
        IUserRepository users,
        IPasswordHasher passwordHasher,
        IAccessTokenIssuer tokenIssuer,
        IUnitOfWork unitOfWork,
        ICurrentUserAccessor currentUser,
        IClock clock,
        ILogger<AuthenticationService> logger)
    {
        _users = users;
        _passwordHasher = passwordHasher;
        _tokenIssuer = tokenIssuer;
        _unitOfWork = unitOfWork;
        _currentUser = currentUser;
        _clock = clock;
        _logger = logger;
    }

    public async Task<AuthenticationResult> RegisterAsync(RegisterCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        ValidatePassword(command.Password);

        string email;
        try
        {
            email = User.NormaliseEmail(command.Email);
        }
        catch (DomainException ex)
        {
            throw new InputValidationException(nameof(RegisterCommand.Email), ex.Message);
        }

        if (await _users.EmailExistsAsync(email, cancellationToken).ConfigureAwait(false))
        {
            throw new ConflictException(
                ApplicationErrorCodes.EmailAlreadyRegistered,
                "An account with that email address already exists.");
        }

        var user = User.Register(
            Guid.CreateVersion7(),
            email,
            command.DisplayName ?? string.Empty,
            _passwordHasher.Hash(command.Password),
            _clock.UtcNow);

        _users.Add(user);
        await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        _logger.LogInformation("Registered user {UserId}.", user.Id);

        return Issue(user);
    }

    public async Task<AuthenticationResult> LoginAsync(LoginCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (string.IsNullOrWhiteSpace(command.Email) || string.IsNullOrWhiteSpace(command.Password))
        {
            throw new InvalidCredentialsException();
        }

        string email;
        try
        {
            email = User.NormaliseEmail(command.Email);
        }
        catch (DomainException)
        {
            // A malformed address is reported exactly like a wrong password so the response
            // cannot be used to probe which addresses are registered.
            throw new InvalidCredentialsException();
        }

        var user = await _users.FindByEmailAsync(email, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            // Spend the same effort anyway: returning early for unknown addresses would leak
            // their existence through response timing.
            _passwordHasher.SpendVerificationEffort(command.Password);
            _logger.LogInformation("Failed sign-in attempt for an unregistered email address.");
            throw new InvalidCredentialsException();
        }

        var outcome = _passwordHasher.Verify(user.PasswordHash, command.Password);
        if (outcome == PasswordVerificationOutcome.Failed)
        {
            _logger.LogInformation("Failed sign-in attempt for user {UserId}.", user.Id);
            throw new InvalidCredentialsException();
        }

        if (outcome == PasswordVerificationOutcome.SuccessRehashNeeded)
        {
            user.ChangePasswordHash(_passwordHasher.Hash(command.Password));
        }

        user.RecordLogin(_clock.UtcNow);
        await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return Issue(user);
    }

    public async Task<CurrentUserDto> GetCurrentAsync(CancellationToken cancellationToken)
    {
        var userId = _currentUser.RequireUserId();

        var user = await _users.FindByIdAsync(userId, cancellationToken).ConfigureAwait(false)
            ?? throw new ResourceNotFoundException(ApplicationErrorCodes.UserNotFound, "The account could not be found.");

        return new CurrentUserDto(user.Id, user.Email, user.DisplayName);
    }

    private AuthenticationResult Issue(User user)
    {
        var token = _tokenIssuer.Issue(user);
        return new AuthenticationResult(user.Id, user.Email, user.DisplayName, token.Value, token.ExpiresAt);
    }

    private static void ValidatePassword(string password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < MinimumPasswordLength)
        {
            throw new InputValidationException(
                nameof(RegisterCommand.Password),
                $"A password must be at least {MinimumPasswordLength} characters.");
        }

        if (password.Length > MaximumPasswordLength)
        {
            // Bounded so an enormous input cannot turn the hash into a denial-of-service vector.
            throw new InputValidationException(
                nameof(RegisterCommand.Password),
                $"A password may not exceed {MaximumPasswordLength} characters.");
        }
    }

}

public sealed class InvalidCredentialsException()
    : ApplicationErrorException(ApplicationErrorCodes.InvalidCredentials, "The email address or password is incorrect.");
