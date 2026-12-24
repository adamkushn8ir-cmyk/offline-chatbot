using Chatbot.Application.Common;

namespace Chatbot.Infrastructure;

/// <summary>The single place the application reads the wall clock.</summary>
internal sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
