using Chatbot.Application.Common;
using Chatbot.Application.Configuration;
using Microsoft.Extensions.Options;

namespace Chatbot.UnitTests.TestSupport;

/// <summary>
/// A clock the test controls.
/// </summary>
/// <remarks>
/// Time is injected everywhere in this codebase precisely so tests never have to sleep or accept
/// "close enough" assertions about timestamps.
/// </remarks>
internal sealed class FixedClock : IClock
{
    public FixedClock(DateTimeOffset? utcNow = null)
    {
        UtcNow = utcNow ?? new DateTimeOffset(2026, 3, 14, 9, 30, 0, TimeSpan.Zero);
    }

    public DateTimeOffset UtcNow { get; private set; }

    public void Advance(TimeSpan amount) => UtcNow = UtcNow.Add(amount);
}

/// <summary>Wraps a plain options instance, so tests configure values without a container.</summary>
internal static class TestOptions
{
    public static IOptions<T> For<T>(T value)
        where T : class => Options.Create(value);

    public static IOptions<RetrievalOptions> Retrieval(Action<RetrievalOptions>? configure = null)
    {
        var options = new RetrievalOptions();
        configure?.Invoke(options);

        return Options.Create(options);
    }

    public static IOptions<ImportOptions> Import(Action<ImportOptions>? configure = null)
    {
        var options = new ImportOptions();
        configure?.Invoke(options);

        return Options.Create(options);
    }

    public static IOptions<ChatOptions> Chat(Action<ChatOptions>? configure = null)
    {
        var options = new ChatOptions();
        configure?.Invoke(options);

        return Options.Create(options);
    }

    public static IOptions<RoutingOptions> Routing(Action<RoutingOptions>? configure = null)
    {
        var options = new RoutingOptions();
        configure?.Invoke(options);

        return Options.Create(options);
    }
}
