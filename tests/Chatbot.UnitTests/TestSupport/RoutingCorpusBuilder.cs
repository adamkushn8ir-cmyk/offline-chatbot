using System.Text;
using Chatbot.Application.Abstractions.Import;
using Chatbot.Application.Chunking;
using Chatbot.Application.Routing;
using Chatbot.Domain.Datasets;
using Chatbot.Infrastructure.Ai.Embeddings;
using Chatbot.Infrastructure.Import.Importers;

namespace Chatbot.UnitTests.TestSupport;

/// <summary>
/// Turns <see cref="RoutingCorpus"/> into datasets carrying the profiles the real import pipeline
/// would have built for them.
/// </summary>
/// <remarks>
/// <para>
/// The profiles are produced by the real importers, the real chunker, the real embedder and the
/// real accumulator, in the same order the pipeline runs them. Hand-writing profiles instead would
/// make the routing tests pass against whatever the test author imagined a profile contains, which
/// is precisely the thing worth checking: most routing failures are not scoring bugs but a term
/// that never reached the profile in the first place.
/// </para>
/// <para>
/// Nothing here touches a database or a network. The embedder is local by design and the datasets
/// are plain domain objects handed straight to a substitute repository.
/// </para>
/// </remarks>
internal static class RoutingCorpusBuilder
{
    public static Task<IReadOnlyList<Dataset>> BuildAsync(Guid userId) => BuildAsync(userId, RoutingCorpus.Files);

    public static async Task<IReadOnlyList<Dataset>> BuildAsync(
        Guid userId,
        IReadOnlyList<(string DatasetName, string FileName, string Content)> files)
    {
        var chunker = new TextChunker(TestOptions.Retrieval());
        var embeddings = new LocalHashingEmbeddingGenerator();
        var clock = new FixedClock();
        var datasets = new List<Dataset>(files.Count);

        foreach (var (datasetName, fileName, content) in files)
        {
            var imported = await ImportAsync(fileName, content).ConfigureAwait(false);
            var profile = new DatasetProfileAccumulator();
            var chunkCount = 0;

            foreach (var document in imported.Documents)
            {
                profile.AddDocument(document);

                var drafts = chunker.Chunk(document);
                var texts = drafts.Select(draft => draft.Text).ToList();
                var vectors = await embeddings.GenerateBatchAsync(texts, CancellationToken.None).ConfigureAwait(false);

                profile.AddChunks(texts, vectors);
                chunkCount += drafts.Count;
            }

            var dataset = Dataset.Create(
                Guid.CreateVersion7(),
                userId,
                datasetName,
                description: null,
                fileName,
                FileTypeOf(fileName),
                Encoding.UTF8.GetByteCount(content),
                contentHash: $"hash-{fileName}",
                imported.ContentKind,
                clock.UtcNow);

            dataset.MarkProcessing(clock.UtcNow);
            dataset.MarkReady(imported.RecordCount, imported.Documents.Count, chunkCount, clock.UtcNow);
            dataset.SetProfile(profile.Build(embeddings.ModelId, clock.UtcNow), clock.UtcNow);

            datasets.Add(dataset);
        }

        return datasets;
    }

    private static async Task<ImportedData> ImportAsync(string fileName, string content)
    {
        IDataImporter importer = Path.GetExtension(fileName) == ".csv"
            ? new CsvImporter(TestOptions.Import())
            : new PlainTextImporter();

        using var file = new MemoryStream(Encoding.UTF8.GetBytes(content));

        return await importer.ImportAsync(file, CancellationToken.None).ConfigureAwait(false);
    }

    private static SourceFileType FileTypeOf(string fileName) => Path.GetExtension(fileName) switch
    {
        ".csv" => SourceFileType.Csv,
        ".md" => SourceFileType.Markdown,
        _ => SourceFileType.Txt,
    };
}
