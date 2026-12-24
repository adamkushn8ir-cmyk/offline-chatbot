using Chatbot.Application.Abstractions.Import;
using Chatbot.Application.Chunking;
using Chatbot.UnitTests.TestSupport;

namespace Chatbot.UnitTests.Chunking;

/// <summary>
/// Chunking, which is what makes a citation true.
/// </summary>
/// <remarks>
/// If chunking merges two rows, "sales.csv - Row 143" points at text that is partly from row 144.
/// The tests here are less about splitting sizes than about provenance surviving the split.
/// </remarks>
public sealed class TextChunkerTests
{
    [Fact]
    public void Chunk_WithRowSegments_EmitsOneChunkPerRowAndKeepsItsNumber()
    {
        var chunker = CreateChunker();

        var document = new ImportedDocument(
            "Table",
            [
                new ImportedSegment("Category: Groceries; Amount: 84.21") { RowNumber = 1 },
                new ImportedSegment("Category: Transport; Amount: 2.90") { RowNumber = 2 },
                new ImportedSegment("Category: Utilities; Amount: 143.55") { RowNumber = 3 },
            ]);

        var chunks = chunker.Chunk(document);

        Assert.Equal(3, chunks.Count);
        Assert.Equal([1, 2, 3], chunks.Select(chunk => chunk.RowNumber));

        // The row a citation names must contain that row's text and nothing else.
        Assert.Contains("143.55", chunks[2].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("84.21", chunks[2].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Chunk_NeverMergesTextAcrossAPageBoundary()
    {
        // Both pages are far below the chunk size, so a naive packer would combine them.
        var chunker = CreateChunker(options => options.ChunkSizeInCharacters = 4000);

        var document = new ImportedDocument(
            "Document",
            [
                new ImportedSegment("The first page discusses pricing.") { PageNumber = 1 },
                new ImportedSegment("The second page discusses staffing.") { PageNumber = 2 },
            ]);

        var chunks = chunker.Chunk(document);

        Assert.Equal(2, chunks.Count);
        Assert.Equal(1, chunks[0].PageNumber);
        Assert.Equal(2, chunks[1].PageNumber);
        Assert.DoesNotContain("staffing", chunks[0].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Chunk_WithLongProse_SplitsIntoOverlappingChunks()
    {
        var chunker = CreateChunker(options =>
        {
            options.ChunkSizeInCharacters = 300;
            options.ChunkOverlapInCharacters = 60;
        });

        var sentence = "This sentence exists to make the paragraph long enough to need splitting. ";
        var document = new ImportedDocument(
            "Document",
            [new ImportedSegment(string.Concat(Enumerable.Repeat(sentence, 20)))]);

        var chunks = chunker.Chunk(document);

        Assert.True(chunks.Count > 1, "Long prose should be split into several chunks.");

        // Overlap exists so a sentence spanning a boundary is still retrievable from one chunk.
        Assert.All(chunks, chunk => Assert.True(chunk.Text.Length <= 300 + 60));
        Assert.Equal(Enumerable.Range(0, chunks.Count), chunks.Select(chunk => chunk.Sequence));
    }

    [Fact]
    public void Chunk_KeepsTheSectionTitleOnEveryChunkItProduced()
    {
        var chunker = CreateChunker();

        var document = new ImportedDocument(
            "Document",
            [new ImportedSegment("Rates are reviewed each quarter.") { SectionTitle = "Pricing" }]);

        var chunks = chunker.Chunk(document);

        Assert.All(chunks, chunk => Assert.Equal("Pricing", chunk.SectionTitle));
    }

    [Fact]
    public void Chunk_IgnoresEmptyAndWhitespaceSegments()
    {
        var chunker = CreateChunker();

        var document = new ImportedDocument(
            "Document",
            [
                new ImportedSegment("   "),
                new ImportedSegment(string.Empty),
                new ImportedSegment("Real content."),
            ]);

        var chunks = chunker.Chunk(document);

        var only = Assert.Single(chunks);
        Assert.Equal("Real content.", only.Text);
    }

    [Fact]
    public void Chunk_WithNoUsableSegments_ProducesNothing()
    {
        var chunker = CreateChunker();

        var chunks = chunker.Chunk(new ImportedDocument("Document", [new ImportedSegment("  ")]));

        Assert.Empty(chunks);
    }

    private static TextChunker CreateChunker(Action<Chatbot.Application.Configuration.RetrievalOptions>? configure = null) =>
        new(TestOptions.Retrieval(configure));
}
