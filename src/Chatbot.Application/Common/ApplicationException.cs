namespace Chatbot.Application.Common;

/// <summary>
/// Base for expected, user-facing failures. Anything deriving from this carries a message
/// that is safe to return verbatim; everything else is reported as a generic error and only
/// the details are logged.
/// </summary>
public abstract class ApplicationErrorException : Exception
{
    protected ApplicationErrorException(string code, string message)
        : base(message)
    {
        Code = code;
    }

    protected ApplicationErrorException(string code, string message, Exception innerException)
        : base(message, innerException)
    {
        Code = code;
    }

    public string Code { get; }
}

/// <summary>The requested resource does not exist, or exists but belongs to another user.</summary>
/// <remarks>
/// Returning "not found" rather than "forbidden" for another user's resource is deliberate:
/// it avoids confirming that an identifier exists.
/// </remarks>
public sealed class ResourceNotFoundException(string code, string message)
    : ApplicationErrorException(code, message);

/// <summary>The caller is authenticated but not allowed to perform this action.</summary>
public sealed class ForbiddenException(string message)
    : ApplicationErrorException(ApplicationErrorCodes.Forbidden, message);

/// <summary>The caller is not authenticated.</summary>
public sealed class UnauthenticatedException(string message)
    : ApplicationErrorException(ApplicationErrorCodes.Unauthenticated, message);

/// <summary>The request conflicts with current state (e.g. a duplicate registration).</summary>
public sealed class ConflictException(string code, string message)
    : ApplicationErrorException(code, message);

/// <summary>Input failed validation. Carries per-field messages for the client to render.</summary>
public sealed class InputValidationException : ApplicationErrorException
{
    public InputValidationException(IReadOnlyDictionary<string, string[]> failures)
        : base(ApplicationErrorCodes.ValidationFailed, "One or more fields are invalid.")
    {
        Failures = failures;
    }

    public InputValidationException(string field, string message)
        : this(new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [message] })
    {
    }

    public IReadOnlyDictionary<string, string[]> Failures { get; }
}
