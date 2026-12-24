using System.ComponentModel.DataAnnotations;

namespace Chatbot.Application.Configuration;

/// <summary>Tunables for chunking, retrieval and prompt budgeting.</summary>
public sealed class RetrievalOptions
{
    public const string SectionName = "Retrieval";

    /// <summary>Target chunk size in characters. Large enough to hold a thought, small enough to stay precise.</summary>
    [Range(200, 4000)]
    public int ChunkSizeInCharacters { get; set; } = 1_200;

    /// <summary>
    /// Characters repeated between neighbouring chunks so a sentence split across a boundary
    /// is still retrievable from either side.
    /// </summary>
    [Range(0, 1000)]
    public int ChunkOverlapInCharacters { get; set; } = 150;

    /// <summary>How many chunks to feed the model per answer.</summary>
    [Range(1, 50)]
    public int TopK { get; set; } = 8;

    /// <summary>
    /// Candidates pulled from the index before re-ranking. Larger values improve recall at
    /// the cost of scoring time.
    /// </summary>
    [Range(10, 2000)]
    public int CandidateLimit { get; set; } = 200;

    /// <summary>
    /// Largest scoped corpus for which an exhaustive vector scan is performed in addition to
    /// the indexed lexical search. Above this size the answer is built from lexical candidates
    /// re-ranked by vector similarity, which stays fast at the cost of some semantic recall.
    /// See docs/ARCHITECTURE.md for the reasoning and the pgvector upgrade path.
    /// </summary>
    [Range(0, 200_000)]
    public int ExhaustiveVectorScanLimit { get; set; } = 5_000;

    /// <summary>
    /// Chunks scoring below this are dropped rather than padded into the prompt. Scores are
    /// normalised fusion scores in the range 0-1, where 1 means the chunk ranked first in both
    /// the lexical and the vector list. The default is deliberately permissive: a chunk that
    /// matched neither path never reaches scoring at all, so this only trims the long tail.
    /// </summary>
    [Range(0.0, 1.0)]
    public double MinimumScore { get; set; } = 0.05;

    /// <summary>Ceiling on retrieved context, so a large dataset cannot blow the model's window.</summary>
    [Range(500, 100_000)]
    public int MaxContextTokens { get; set; } = 6_000;

    /// <summary>Chunks embedded per batch during import.</summary>
    [Range(1, 512)]
    public int EmbeddingBatchSize { get; set; } = 64;
}
