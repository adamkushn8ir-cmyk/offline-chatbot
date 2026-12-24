namespace Chatbot.Application.Common;

/// <summary>
/// Indirection over the system clock. Domain factories take the current time as a parameter,
/// so this is the single place that reads it - which makes every time-dependent rule testable.
/// </summary>
public interface IClock
{
    DateTimeOffset UtcNow { get; }
}
