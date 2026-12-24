using System.Globalization;
using System.Security.Claims;
using Chatbot.Application.Common;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Chatbot.Api.Security;

/// <summary>
/// Reads the authenticated user from the validated bearer token.
/// </summary>
/// <remarks>
/// <para>
/// This is the only place a user identity enters the application, and it comes from a token the
/// server signed and has just verified - never from a route value, a query string or a request
/// body. That is what makes "a user cannot reach another user's data" enforceable rather than
/// merely intended.
/// </para>
/// <para>
/// The claim read is <c>sub</c>. Inbound claim mapping is switched off in the bearer
/// configuration, so the claim type here is the one in the token, not a .NET-legacy URI.
/// </para>
/// </remarks>
internal sealed class CurrentUserAccessor : ICurrentUserAccessor
{
    private readonly IHttpContextAccessor _httpContextAccessor;

    public CurrentUserAccessor(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    public Guid? UserId
    {
        get
        {
            var principal = _httpContextAccessor.HttpContext?.User;
            if (principal?.Identity?.IsAuthenticated != true)
            {
                return null;
            }

            var subject = principal.FindFirstValue(JwtRegisteredClaimNames.Sub);

            return Guid.TryParse(subject, CultureInfo.InvariantCulture, out var userId) ? userId : null;
        }
    }

    public Guid RequireUserId() =>
        UserId ?? throw new UnauthenticatedException("You must sign in to perform this action.");
}
