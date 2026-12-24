using Chatbot.Application.Abstractions.Ai;
using Chatbot.Application.Abstractions.Persistence;
using Chatbot.Application.Abstractions.Retrieval;
using Chatbot.Application.Retrieval;
using Chatbot.Domain.Datasets;
using Chatbot.UnitTests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Chatbot.UnitTests.Retrieval;

/// <summary>
/// The single most important guarantee in the system: a question can only ever be answered from
/// datasets the asking user owns.
/// </summary>
/// <remarks>
/// These tests assert the property at two independent layers, because one layer failing must not
/// be enough to leak data: the search query type refuses to be constructed without a dataset
/// scope, and the retrieval service refuses to pass through an id the repository did not
/// confirm the user owns.
/// </remarks>
public sealed class DatasetIsolationTests
{
    private static readonly Guid AliceId = Guid.Parse("0195a000-0000-7000-8000-00000000a11c");
    private static readonly Guid MalloryId = Guid.Parse("0195a000-0000-7000-8000-0000000ba110");

    [Fact]
    public void ChunkSearchQuery_WithNoDatasets_CannotBeConstructed()
    {
        var exception = Assert.Throws<ArgumentException>(() =>
            new ChunkSearchQuery([], "anything", [0.1f], "model", 8));

        // The wording matters as much as the throw: it records why the restriction exists.
        Assert.Contains("global search", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ChunkSearchQuery_WithEmptyGuid_CannotBeConstructed() =>
        Assert.Throws<ArgumentException>(() =>
            new ChunkSearchQuery([Guid.Empty], "anything", [0.1f], "model", 8));

    [Fact]
    public async Task RetrieveAsync_ForAnotherUsersDataset_NeverReachesTheSearchIndex()
    {
        var aliceDatasetId = Guid.CreateVersion7();

        var datasets = Substitute.For<IDatasetRepository>();

        // The repository is the gate. Asked on Mallory's behalf, it reports that she owns none of
        // the requested datasets - which is exactly what a real query scoped to her user id does.
        datasets
            .GetQueryableAsync(Arg.Any<IReadOnlyCollection<Guid>>(), MalloryId, Arg.Any<CancellationToken>())
            .Returns([]);

        var index = Substitute.For<IChunkSearchIndex>();
        var service = CreateService(datasets, index);

        var context = await service.RetrieveAsync(
            "How much was the electricity bill?",
            [aliceDatasetId],
            MalloryId,
            CancellationToken.None);

        Assert.False(context.HasContent);
        Assert.Empty(context.Citations);

        // Not merely "returned nothing" - the search was never issued at all. A test that only
        // checked the result would still pass if the service searched and then filtered, which
        // would mean another user's content had already been read out of the database.
        await index.DidNotReceiveWithAnyArgs().SearchAsync(default!, default);
    }

    [Fact]
    public async Task RetrieveAsync_WithAMixOfOwnedAndForeignDatasets_SearchesOnlyTheOwnedOnes()
    {
        var ownedId = Guid.CreateVersion7();
        var foreignId = Guid.CreateVersion7();

        var owned = CreateDataset(ownedId, AliceId, "Alice's expenses");

        var datasets = Substitute.For<IDatasetRepository>();
        datasets
            .GetQueryableAsync(Arg.Any<IReadOnlyCollection<Guid>>(), AliceId, Arg.Any<CancellationToken>())
            .Returns([owned]);

        var index = Substitute.For<IChunkSearchIndex>();
        index.SearchAsync(Arg.Any<ChunkSearchQuery>(), Arg.Any<CancellationToken>()).Returns([]);

        var service = CreateService(datasets, index);

        await service.RetrieveAsync("anything", [ownedId, foreignId], AliceId, CancellationToken.None);

        var query = index.ReceivedCalls()
            .Select(call => call.GetArguments()[0])
            .OfType<ChunkSearchQuery>()
            .Single();

        Assert.Equal([ownedId], query.DatasetIds);
        Assert.DoesNotContain(foreignId, query.DatasetIds);
    }

    [Fact]
    public async Task RetrieveAsync_WithNoRequestedDatasets_DoesNotSearch()
    {
        var datasets = Substitute.For<IDatasetRepository>();
        var index = Substitute.For<IChunkSearchIndex>();

        var service = CreateService(datasets, index);

        var context = await service.RetrieveAsync("anything", [], AliceId, CancellationToken.None);

        Assert.False(context.HasContent);
        await index.DidNotReceiveWithAnyArgs().SearchAsync(default!, default);

        // No selection means general knowledge, which must not become "search everything".
        await datasets.DidNotReceiveWithAnyArgs()
            .GetQueryableAsync(default!, default, default);
    }

    [Fact]
    public void Dataset_EnsureOwnedBy_RejectsAnotherUser()
    {
        var dataset = CreateDataset(Guid.CreateVersion7(), AliceId, "Alice's expenses");

        Assert.Throws<Chatbot.Domain.Common.DomainException>(() => dataset.EnsureOwnedBy(MalloryId));

        // The owner's own check is a no-op rather than a throw, so the guard is safe to call
        // on every path without a conditional around it.
        dataset.EnsureOwnedBy(AliceId);
    }

    private static RetrievalService CreateService(IDatasetRepository datasets, IChunkSearchIndex index)
    {
        var embeddings = Substitute.For<IEmbeddingGenerator>();
        embeddings.ModelId.Returns("test-model");
        embeddings
            .GenerateAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns([0.1f, 0.2f, 0.3f]);

        return new RetrievalService(
            datasets,
            index,
            embeddings,
            TestOptions.Retrieval(),
            NullLogger<RetrievalService>.Instance);
    }

    private static Dataset CreateDataset(Guid id, Guid userId, string name)
    {
        var clock = new FixedClock();

        var dataset = Dataset.Create(
            id,
            userId,
            name,
            description: null,
            originalFileName: $"{name}.csv",
            fileType: SourceFileType.Csv,
            fileSizeBytes: 1024,
            contentHash: new string('a', 64),
            contentKind: DatasetContentKind.Records,
            utcNow: clock.UtcNow);

        dataset.MarkProcessing(clock.UtcNow);
        dataset.MarkReady(recordCount: 10, documentCount: 1, chunkCount: 10, utcNow: clock.UtcNow);

        return dataset;
    }
}
