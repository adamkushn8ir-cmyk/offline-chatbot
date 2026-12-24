using System.Globalization;
using System.Text;
using Chatbot.Application.Abstractions.Ai;
using Chatbot.Application.Abstractions.Persistence;
using Chatbot.Application.Abstractions.Retrieval;
using Chatbot.Application.Configuration;
using Chatbot.Application.Routing;
using Chatbot.Application.Text;
using Chatbot.Domain.Conversations;
using Chatbot.Domain.Datasets;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Chatbot.Application.Retrieval;

/// <summary>
/// The single path from a question to grounded context.
/// </summary>
/// <remarks>
/// Ownership is resolved here, before any search runs: the requested dataset ids are
/// intersected with the datasets the user actually owns and that are ready to query, and only
/// that intersection reaches the index. A client asking for someone else's dataset id gets an
/// empty scope, not an error and not a result.
/// </remarks>
public sealed class RetrievalService : IRetrievalService
{
    private readonly IDatasetRepository _datasets;
    private readonly IChunkSearchIndex _index;
    private readonly IEmbeddingGenerator _embeddings;
    private readonly RetrievalOptions _options;
    private readonly ILogger<RetrievalService> _logger;

    public RetrievalService(
        IDatasetRepository datasets,
        IChunkSearchIndex index,
        IEmbeddingGenerator embeddings,
        IOptions<RetrievalOptions> options,
        ILogger<RetrievalService> logger)
    {
        ArgumentNullException.ThrowIfNull(options);

        _datasets = datasets;
        _index = index;
        _embeddings = embeddings;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<RetrievedContext> RetrieveAsync(
        string question,
        IReadOnlyCollection<Guid> requestedDatasetIds,
        Guid userId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requestedDatasetIds);

        if (string.IsNullOrWhiteSpace(question) || requestedDatasetIds.Count == 0)
        {
            return RetrievedContext.Empty;
        }

        var authorised = await _datasets
            .GetQueryableAsync(requestedDatasetIds, userId, cancellationToken)
            .ConfigureAwait(false);

        if (authorised.Count == 0)
        {
            _logger.LogInformation(
                "Retrieval skipped: none of the {RequestedCount} requested datasets are owned by the user and ready.",
                requestedDatasetIds.Count);
            return RetrievedContext.Empty;
        }

        if (authorised.Count != requestedDatasetIds.Count)
        {
            // Not an error: a dataset may still be processing, or the id may not be theirs.
            // Either way the answer is grounded only in what we were allowed to read.
            _logger.LogInformation(
                "Retrieval scope narrowed from {RequestedCount} to {AuthorisedCount} datasets.",
                requestedDatasetIds.Count,
                authorised.Count);
        }

        var queryEmbedding = await _embeddings.GenerateAsync(question, cancellationToken).ConfigureAwait(false);

        var query = new ChunkSearchQuery(
            [.. authorised.Select(d => d.Id)],
            question,
            queryEmbedding,
            _embeddings.ModelId,
            _options.TopK)
        {
            ExpandedTerms = Expand(question),
        };

        var matches = await _index.SearchAsync(query, cancellationToken).ConfigureAwait(false);

        var relevant = matches.Where(m => m.Score >= _options.MinimumScore).ToList();
        if (relevant.Count == 0)
        {
            _logger.LogInformation(
                "Retrieval found no chunk above the minimum score across {DatasetCount} datasets.",
                authorised.Count);
            return RetrievedContext.Empty;
        }

        return Build(relevant, authorised);
    }

    /// <summary>
    /// The question's own words followed by their associations, so that "energy costs" finds the
    /// electricity bill inside a dataset and not merely the dataset it lives in.
    /// </summary>
    private static List<string> Expand(string question)
    {
        var terms = TextTokenizer.DistinctTerms(question);

        return [.. terms.Concat(terms.SelectMany(QueryExpansionLexicon.Expand)).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    /// Formats the retrieved chunks for the prompt and produces exactly one citation per
    /// included chunk. Chunks dropped by the token budget produce no citation, so the source
    /// list never claims something the model was not shown.
    /// </summary>
    private RetrievedContext Build(List<ScoredChunk> matches, IReadOnlyList<Dataset> datasets)
    {
        var datasetNames = datasets.ToDictionary(d => d.Id, d => d.Name);

        var builder = new StringBuilder();
        var citations = new List<MessageCitation>(matches.Count);
        var usedDatasets = new List<string>();
        var tokenBudget = _options.MaxContextTokens;

        foreach (var match in matches)
        {
            if (match.ApproximateTokenCount > tokenBudget)
            {
                // Keep going: a later chunk may be small enough to still add value.
                continue;
            }

            tokenBudget -= match.ApproximateTokenCount;

            var datasetName = datasetNames.TryGetValue(match.DatasetId, out var name) ? name : match.DatasetName;
            var reference = FormatReference(match);

            builder.Append("[source ")
                .Append((citations.Count + 1).ToString(CultureInfo.InvariantCulture))
                .Append(" | dataset: ")
                .Append(datasetName)
                .Append(" | ")
                .Append(reference)
                .AppendLine("]")
                .AppendLine(match.Content)
                .AppendLine();

            citations.Add(new MessageCitation(
                match.DatasetId,
                datasetName,
                match.DocumentId,
                match.ChunkId,
                match.SourceFile,
                match.PageNumber,
                match.RowNumber,
                match.SectionTitle,
                Excerpt(match.Content)));

            if (!usedDatasets.Contains(datasetName, StringComparer.Ordinal))
            {
                usedDatasets.Add(datasetName);
            }
        }

        return citations.Count == 0
            ? RetrievedContext.Empty
            : new RetrievedContext(builder.ToString().TrimEnd(), citations, usedDatasets);
    }

    private static string FormatReference(ScoredChunk chunk)
    {
        if (chunk.PageNumber is { } page)
        {
            return $"{chunk.SourceFile}, page {page.ToString(CultureInfo.InvariantCulture)}";
        }

        if (chunk.RowNumber is { } row)
        {
            return $"{chunk.SourceFile}, row {row.ToString(CultureInfo.InvariantCulture)}";
        }

        return string.IsNullOrWhiteSpace(chunk.SectionTitle)
            ? chunk.SourceFile
            : $"{chunk.SourceFile}, {chunk.SectionTitle}";
    }

    /// <summary>Short preview shown under the answer so the user can judge the source at a glance.</summary>
    private static string Excerpt(string content)
    {
        const int maxLength = 220;

        var normalised = content.ReplaceLineEndings(" ").Trim();
        return normalised.Length <= maxLength ? normalised : normalised[..maxLength].TrimEnd() + "...";
    }
}
