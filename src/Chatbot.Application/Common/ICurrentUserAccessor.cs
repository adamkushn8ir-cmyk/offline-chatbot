namespace Chatbot.Application.Common;

/// <summary>
/// Supplies the authenticated user for the current request. Application services take the
/// user identity from here rather than from request payloads, so the frontend cannot assert
/// an identity it does not hold.
/// </summary>
public interface ICurrentUserAccessor
{
    /// <summary>Authenticated user id, or null when the request is anonymous.</summary>
    Guid? UserId { get; }

    /// <summary>Authenticated user id, throwing <see cref="UnauthenticatedException"/> when absent.</summary>
    Guid RequireUserId();
}
