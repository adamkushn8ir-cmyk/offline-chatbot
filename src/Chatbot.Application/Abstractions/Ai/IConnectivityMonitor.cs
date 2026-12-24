namespace Chatbot.Application.Abstractions.Ai;

/// <summary>
/// Server-side view of whether outbound internet is usable.
/// </summary>
/// <remarks>
/// Connectivity is treated as a normal state, not an error: callers ask before acting rather
/// than discovering it through a thrown exception.
/// </remarks>
public interface IConnectivityMonitor
{
    /// <summary>Last known state without performing a probe. Safe to call on every request.</summary>
    bool IsOnline { get; }

    /// <summary>When the state was last established.</summary>
    DateTimeOffset LastCheckedAt { get; }

    /// <summary>
    /// Returns the cached state, refreshing it only if the cache has expired.
    /// Never throws: a failed probe means "offline".
    /// </summary>
    Task<bool> IsOnlineAsync(CancellationToken cancellationToken);

    /// <summary>Forces an immediate probe, ignoring the cache.</summary>
    Task<bool> RefreshAsync(CancellationToken cancellationToken);
}
