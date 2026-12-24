using Chatbot.Application.Abstractions.Retrieval;
using Chatbot.Application.Configuration;
using Chatbot.Infrastructure.Persistence;
using Chatbot.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NpgsqlTypes;

namespace Chatbot.Infrastructure.Retrieval;

/// <summary>
/// Dataset-scoped hybrid retrieval over PostgreSQL.
/// </summary>
/// <remarks>
/// <para>
/// Two independent recall paths are combined, because each fails where the other works:
/// </para>
/// <list type="number">
/// <item>
/// <b>Lexical.</b> A GIN-indexed <c>tsvector</c> match ranked by <c>ts_rank</c>. Finds exact
/// terms - names, codes, figures - and stays fast on any corpus size because it is an index
/// lookup.
/// </item>
/// <item>
/// <b>Vector.</b> Cosine similarity over the stored embeddings. Finds passages that answer the
/// question in different words. Without a vector index this is a scan, so it runs exhaustively
/// only while the scoped corpus is at or under <see cref="RetrievalOptions.ExhaustiveVectorScanLimit"/>;
/// beyond that it re-ranks the lexical candidates instead.
/// </item>
/// </list>
/// <para>
/// The two ranked lists are merged with Reciprocal Rank Fusion, which needs no score
/// calibration between them - only the ordering each produced.
/// </para>
/// <para>
/// Every query in this class filters on <c>DatasetId = ANY(@ids)</c> against the id list the
/// caller already authorised. There is no code path that omits that predicate.
/// </para>
/// </remarks>
internal sealed class PostgresHybridChunkSearchIndex : IChunkSearchIndex
{
    /// <summary>
    /// Reciprocal Rank Fusion damping constant. 60 is the value from the original paper and
    /// keeps any single list from dominating on the strength of one top hit alone.
    /// </summary>
    private const double RrfDamping = 60d;

    private readonly ChatbotDbContext _context;
    private readonly RetrievalOptions _options;
    private readonly ILogger<PostgresHybridChunkSearchIndex> _logger;

    public PostgresHybridChunkSearchIndex(
        ChatbotDbContext context,
        IOptions<RetrievalOptions> options,
        ILogger<PostgresHybridChunkSearchIndex> logger)
    {
        ArgumentNullException.ThrowIfNull(options);

        _context = context;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<IReadOnlyList<ScoredChunk>> SearchAsync(
        ChunkSearchQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var datasetIds = query.DatasetIds.ToArray();

        var lexicalRanks = await SearchLexicallyAsync(datasetIds, query, cancellationToken).ConfigureAwait(false);
        var vectorRanks = await SearchByVectorAsync(datasetIds, query, lexicalRanks, cancellationToken)
            .ConfigureAwait(false);

        var fused = Fuse(lexicalRanks, vectorRanks, query.TopK);
        if (fused.Count == 0)
        {
            return [];
        }

        return await LoadAsync(datasetIds, fused, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Ranked chunk ids from the full-text index, best first: rows matching the question as it was
    /// asked, then rows matching any one of its words or their associations.
    /// </summary>
    private async Task<Dictionary<Guid, int>> SearchLexicallyAsync(
        Guid[] datasetIds,
        ChunkSearchQuery query,
        CancellationToken cancellationToken)
    {
        // websearch_to_tsquery accepts raw user input safely: it never errors on odd
        // punctuation, so an unusual question degrades to fewer matches rather than a failure.
        var literal = await MatchTextAsync(datasetIds, query.QueryText, cancellationToken).ConfigureAwait(false);

        // The literal query needs every word present, which a question phrased in different words
        // from the file never satisfies. The second pass asks for any of them.
        var expanded = query.ExpandedTerms.Count > 0 && literal.Count < _options.CandidateLimit
            ? await MatchTextAsync(datasetIds, string.Join(" OR ", query.ExpandedTerms), cancellationToken)
                .ConfigureAwait(false)
            : [];

        var ranks = new Dictionary<Guid, int>(literal.Count + expanded.Count);
        foreach (var id in literal.Concat(expanded))
        {
            ranks.TryAdd(id, ranks.Count + 1);
        }

        return ranks;
    }

    private Task<List<Guid>> MatchTextAsync(Guid[] datasetIds, string text, CancellationToken cancellationToken) =>
        _context.DocumentChunks
            .AsNoTracking()
            .Where(c => datasetIds.Contains(c.DatasetId)
                && EF.Property<NpgsqlTsVector>(c, DocumentChunkConfiguration.SearchVectorProperty)
                    .Matches(EF.Functions.WebSearchToTsQuery(
                        DocumentChunkConfiguration.TextSearchConfiguration,
                        text)))
            .OrderByDescending(c => EF.Property<NpgsqlTsVector>(c, DocumentChunkConfiguration.SearchVectorProperty)
                .Rank(EF.Functions.WebSearchToTsQuery(
                    DocumentChunkConfiguration.TextSearchConfiguration,
                    text)))
            .ThenBy(c => c.Id)
            .Take(_options.CandidateLimit)
            .Select(c => c.Id)
            .ToListAsync(cancellationToken);

    /// <summary>
    /// Ranked chunk ids by cosine similarity. Scans the whole scoped corpus when it is small
    /// enough; otherwise scores only the lexical candidates so the cost stays bounded.
    /// </summary>
    private async Task<Dictionary<Guid, int>> SearchByVectorAsync(
        Guid[] datasetIds,
        ChunkSearchQuery query,
        Dictionary<Guid, int> lexicalRanks,
        CancellationToken cancellationToken)
    {
        var lexicalCandidateIds = lexicalRanks.Keys;

        var scoped = _context.DocumentChunks
            .AsNoTracking()
            .Where(c => datasetIds.Contains(c.DatasetId)
                && c.Embedding != null
                && c.EmbeddingModel == query.EmbeddingModel);

        var scopedCount = await scoped.CountAsync(cancellationToken).ConfigureAwait(false);
        if (scopedCount == 0)
        {
            // Either nothing is embedded yet, or the datasets were indexed by a different model.
            _logger.LogInformation(
                "No chunks embedded with model {EmbeddingModel} are in scope; using lexical results only.",
                query.EmbeddingModel);
            return [];
        }

        if (scopedCount > _options.ExhaustiveVectorScanLimit)
        {
            if (lexicalCandidateIds.Count == 0)
            {
                _logger.LogInformation(
                    "Scoped corpus of {ChunkCount} chunks exceeds the exhaustive scan limit and the lexical "
                        + "search returned nothing; no vector candidates were considered.",
                    scopedCount);
                return [];
            }

            var candidateIds = lexicalCandidateIds.ToArray();
            scoped = scoped.Where(c => candidateIds.Contains(c.Id));
        }

        // Only the id and the vector cross the wire here; the text is fetched once, for the
        // handful of chunks that actually survive fusion.
        var vectors = await scoped
            .Select(c => new { c.Id, c.Embedding })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var scored = new List<(Guid Id, double Score)>(vectors.Count);
        foreach (var candidate in vectors)
        {
            if (candidate.Embedding is null)
            {
                continue;
            }

            scored.Add((candidate.Id, VectorMath.CosineSimilarity(candidate.Embedding, query.QueryEmbedding)));
        }

        var ranks = new Dictionary<Guid, int>(Math.Min(scored.Count, _options.CandidateLimit));
        var rank = 1;

        foreach (var entry in scored
            .OrderByDescending(s => s.Score)
            .ThenBy(s => s.Id)
            .Take(_options.CandidateLimit))
        {
            ranks[entry.Id] = rank++;
        }

        return ranks;
    }

    /// <summary>
    /// Best score Reciprocal Rank Fusion can produce: first place in both lists. Raw RRF
    /// values are tiny (about 0.033 at best) and depend only on rank, so they are divided by
    /// this constant to give a stable 0-1 score that means the same thing on every query.
    /// A fixed <see cref="RetrievalOptions.MinimumScore"/> is only meaningful against a fixed
    /// scale, which is why the normalisation is against the theoretical maximum rather than
    /// against the best result of this particular query.
    /// </summary>
    private const double MaximumRrfScore = 2d / (RrfDamping + 1d);

    /// <summary>
    /// Reciprocal Rank Fusion: each list contributes 1/(k + rank). A chunk found by both paths
    /// outranks one found by either alone, without needing the two score scales to be comparable.
    /// </summary>
    private static List<(Guid Id, double Score)> Fuse(
        Dictionary<Guid, int> lexicalRanks,
        Dictionary<Guid, int> vectorRanks,
        int topK)
    {
        var scores = new Dictionary<Guid, double>(lexicalRanks.Count + vectorRanks.Count);

        foreach (var (id, rank) in lexicalRanks)
        {
            scores[id] = 1d / (RrfDamping + rank);
        }

        foreach (var (id, rank) in vectorRanks)
        {
            var contribution = 1d / (RrfDamping + rank);
            scores[id] = scores.TryGetValue(id, out var existing) ? existing + contribution : contribution;
        }

        return [.. scores
            .OrderByDescending(entry => entry.Value)
            .ThenBy(entry => entry.Key)
            .Take(topK)
            .Select(entry => (entry.Key, entry.Value / MaximumRrfScore))];
    }

    /// <summary>
    /// Loads the winning chunks with the provenance a citation needs. The dataset filter is
    /// repeated here so that even a corrupted id list cannot pull a row from another dataset.
    /// </summary>
    private async Task<IReadOnlyList<ScoredChunk>> LoadAsync(
        Guid[] datasetIds,
        List<(Guid Id, double Score)> fused,
        CancellationToken cancellationToken)
    {
        var ids = fused.Select(f => f.Id).ToArray();

        var rows = await (
            from chunk in _context.DocumentChunks.AsNoTracking()
            join document in _context.Documents.AsNoTracking() on chunk.DocumentId equals document.Id
            join dataset in _context.Datasets.AsNoTracking() on chunk.DatasetId equals dataset.Id
            where ids.Contains(chunk.Id) && datasetIds.Contains(chunk.DatasetId)
            select new
            {
                chunk.Id,
                chunk.DatasetId,
                DatasetName = dataset.Name,
                chunk.DocumentId,
                DocumentTitle = document.Title,
                document.SourceReference,
                chunk.PageNumber,
                chunk.RowNumber,
                chunk.SectionTitle,
                chunk.Content,
                chunk.ApproximateTokenCount,
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var byId = rows.ToDictionary(r => r.Id);

        // Reordered to match the fused ranking: the database returned them in an arbitrary order.
        var results = new List<ScoredChunk>(fused.Count);
        foreach (var (id, score) in fused)
        {
            if (!byId.TryGetValue(id, out var row))
            {
                continue;
            }

            results.Add(new ScoredChunk(
                row.Id,
                row.DatasetId,
                row.DatasetName,
                row.DocumentId,
                row.DocumentTitle,
                row.SourceReference,
                row.PageNumber,
                row.RowNumber,
                row.SectionTitle,
                row.Content,
                row.ApproximateTokenCount,
                score));
        }

        return results;
    }
}
