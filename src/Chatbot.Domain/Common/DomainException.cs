namespace Chatbot.Domain.Common;

/// <summary>
/// Raised when an operation would leave a domain object in an invalid state.
/// Carries a stable machine-readable code so the API can translate it into a
/// safe error response without leaking internal detail.
/// </summary>
public sealed class DomainException : Exception
{
    public DomainException(string code, string message)
        : base(message)
    {
        Code = code;
    }

    public DomainException(string code, string message, Exception innerException)
        : base(message, innerException)
    {
        Code = code;
    }

    public string Code { get; }
}
