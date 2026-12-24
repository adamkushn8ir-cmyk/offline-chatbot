namespace Chatbot.Application.Abstractions.Persistence;

/// <summary>
/// Reports whether the database is reachable, without exposing any part of the provider to
/// the caller.
/// </summary>
/// <remarks>
/// The health endpoint needs to answer "is the database up?" but the API layer must not take a
/// dependency on EF Core or Npgsql to find out. This abstraction is the whole of what the API
/// needs, and the answer is a plain boolean: a connection error is a health result, not an
/// exception to be surfaced.
/// </remarks>
public interface IDatabaseHealthProbe
{
    /// <summary>Returns true when a round-trip to the database succeeded.</summary>
    Task<bool> CanConnectAsync(CancellationToken cancellationToken);
}
