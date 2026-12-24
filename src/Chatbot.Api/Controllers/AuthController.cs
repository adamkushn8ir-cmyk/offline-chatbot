using Chatbot.Api.Configuration;
using Chatbot.Api.Contracts;
using Chatbot.Application.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Chatbot.Api.Controllers;

/// <summary>
/// Registration and sign-in.
/// </summary>
/// <remarks>
/// The only anonymous endpoints in the application, and therefore the only ones exposed to
/// untrusted volume - hence the dedicated rate-limit policy.
/// </remarks>
[ApiController]
[Route("api/auth")]
[Produces("application/json")]
public sealed class AuthController : ControllerBase
{
    private readonly IAuthenticationService _authentication;

    public AuthController(IAuthenticationService authentication)
    {
        _authentication = authentication;
    }

    /// <summary>Creates an account and returns a bearer token.</summary>
    [HttpPost("register")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitingOptions.AuthenticationPolicy)]
    [ProducesResponseType<AuthenticationResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AuthenticationResponse>> RegisterAsync(
        [FromBody] RegisterRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var result = await _authentication
            .RegisterAsync(
                new RegisterCommand(request.Email, request.Password, request.DisplayName),
                cancellationToken)
            .ConfigureAwait(false);

        return Created(string.Empty, ToResponse(result));
    }

    /// <summary>Exchanges credentials for a bearer token.</summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitingOptions.AuthenticationPolicy)]
    [ProducesResponseType<AuthenticationResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<AuthenticationResponse>> LoginAsync(
        [FromBody] LoginRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var result = await _authentication
            .LoginAsync(new LoginCommand(request.Email, request.Password), cancellationToken)
            .ConfigureAwait(false);

        return Ok(ToResponse(result));
    }

    /// <summary>Returns the signed-in user, so a client holding a stored token can restore its session.</summary>
    [HttpGet("me")]
    [Authorize]
    [ProducesResponseType<CurrentUserResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<CurrentUserResponse>> GetCurrentAsync(CancellationToken cancellationToken)
    {
        var user = await _authentication.GetCurrentAsync(cancellationToken).ConfigureAwait(false);

        return Ok(new CurrentUserResponse(user.UserId, user.Email, user.DisplayName));
    }

    private static AuthenticationResponse ToResponse(AuthenticationResult result) =>
        new(result.UserId, result.Email, result.DisplayName, result.AccessToken, result.ExpiresAt);
}
