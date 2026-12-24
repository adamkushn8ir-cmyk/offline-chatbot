using Chatbot.Application.Abstractions.Ai;
using Chatbot.Infrastructure.Ai;
using Chatbot.Infrastructure.Ai.Embeddings;
using Chatbot.Infrastructure.Retrieval;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Chatbot.UnitTests.Ai;

/// <summary>
/// The local embedding generator.
/// </summary>
/// <remarks>
/// Two properties matter and nothing else does. Determinism, because vectors are persisted and a
/// query embedded later must be comparable to a chunk embedded during import; and unit length,
/// because the cosine similarity used at retrieval assumes it.
/// </remarks>
public sealed class LocalEmbeddingTests
{
    private static readonly LocalHashingEmbeddingGenerator Generator = new();

    [Fact]
    public async Task GenerateAsync_ForTheSameText_ProducesTheSameVector()
    {
        var first = await Generator.GenerateAsync("January electricity bill", CancellationToken.None);
        var second = await Generator.GenerateAsync("January electricity bill", CancellationToken.None);

        Assert.Equal(first, second);
    }

    [Fact]
    public async Task GenerateAsync_ProducesAUnitLengthVectorOfTheDeclaredSize()
    {
        var vector = await Generator.GenerateAsync("Utilities: City Power 143.55", CancellationToken.None);

        Assert.Equal(Generator.Dimensions, vector.Length);

        var magnitude = Math.Sqrt(vector.Sum(component => (double)component * component));
        Assert.Equal(1.0, magnitude, precision: 4);
    }

    [Fact]
    public async Task GenerateAsync_ForEmptyText_ReturnsAZeroVectorRatherThanThrowing()
    {
        // Empty content reaches here from a document that parsed but yielded nothing useful.
        // A zero vector simply never matches, which is the correct outcome.
        var vector = await Generator.GenerateAsync("   ", CancellationToken.None);

        Assert.Equal(Generator.Dimensions, vector.Length);
        Assert.All(vector, component => Assert.Equal(0f, component));
    }

    [Fact]
    public async Task GenerateBatchAsync_ReturnsOneVectorPerInputInOrder()
    {
        string[] texts = ["groceries", "transport", "utilities"];

        var batch = await Generator.GenerateBatchAsync(texts, CancellationToken.None);
        var individually = new List<float[]>();

        foreach (var text in texts)
        {
            individually.Add(await Generator.GenerateAsync(text, CancellationToken.None));
        }

        Assert.Equal(texts.Length, batch.Count);

        for (var i = 0; i < texts.Length; i++)
        {
            Assert.Equal(individually[i], batch[i]);
        }
    }

    [Fact]
    public async Task RelatedTextScoresHigherThanUnrelatedText()
    {
        var query = await Generator.GenerateAsync("electricity bill", CancellationToken.None);
        var related = await Generator.GenerateAsync(
            "Category: Utilities; Notes: January electricity bill",
            CancellationToken.None);
        var unrelated = await Generator.GenerateAsync(
            "Category: Transport; Notes: Subway fare",
            CancellationToken.None);

        Assert.True(
            VectorMath.CosineSimilarity(query, related) > VectorMath.CosineSimilarity(query, unrelated),
            "The matching row should score above the unrelated one.");
    }

    [Fact]
    public void RequiresNetwork_IsFalse() =>
        // The whole point: a dataset question needs no network at all.
        Assert.False(Generator.RequiresNetwork);
}

/// <summary>Provider selection.</summary>
public sealed class ChatProviderSelectorTests
{
    [Fact]
    public async Task SelectAsync_WhenTheOnlineProviderIsAvailable_PrefersIt()
    {
        var online = Substitute.For<IOnlineChatProvider>();
        online.IsAvailableAsync(Arg.Any<CancellationToken>()).Returns(true);

        var offline = Substitute.For<IOfflineChatProvider>();

        var selector = new ChatProviderSelector(online, offline, NullLogger<ChatProviderSelector>.Instance);
        var selection = await selector.SelectAsync(CancellationToken.None);

        Assert.Same(online, selection.Provider);
        Assert.True(selection.IsOnline);
    }

    [Fact]
    public async Task SelectAsync_WhenTheOnlineProviderIsUnavailable_UsesTheLocalOne()
    {
        var online = Substitute.For<IOnlineChatProvider>();
        online.IsAvailableAsync(Arg.Any<CancellationToken>()).Returns(false);

        var offline = Substitute.For<IOfflineChatProvider>();

        var selector = new ChatProviderSelector(online, offline, NullLogger<ChatProviderSelector>.Instance);
        var selection = await selector.SelectAsync(CancellationToken.None);

        Assert.Same(offline, selection.Provider);
        Assert.False(selection.IsOnline);

        // Offline is a normal path, so nothing about it is an error condition.
        await offline.DidNotReceiveWithAnyArgs().GenerateResponseAsync(default!, default);
    }
}
