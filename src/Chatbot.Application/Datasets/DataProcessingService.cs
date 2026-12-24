using Chatbot.Application.Abstractions.Ai;
using Chatbot.Application.Abstractions.Import;
using Chatbot.Application.Abstractions.Persistence;
using Chatbot.Application.Chunking;
using Chatbot.Application.Configuration;
using Chatbot.Application.Common;
using Chatbot.Application.Routing;
using Chatbot.Domain.Datasets;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Chatbot.Application.Datasets;

/// <summary>
/// Runs the import pipeline for one dataset:
/// validation, extraction, normalisation, chunking, metadata, embedding, indexing.
/// </summary>
public interface IDataProcessingService
{
    Task ProcessAsync(Guid datasetId, CancellationToken cancellationToken);
}

/// <summary>
/// Executes the pipeline outside the request. Every stage reports through the dataset's
/// status, and a failure always produces a user-safe reason rather than a silent stall
///.
/// </summary>
public sealed class DataProcessingService : IDataProcessingService
{
    private readonly IDatasetRepository _datasets;
    private readonly IDatasetIngestionStore _ingestion;
    private readonly IUploadStagingStore _staging;
    private readonly IImporterRegistry _importers;
    private readonly IChunker _chunker;
    private readonly IEmbeddingGenerator _embeddings;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;
    private readonly RetrievalOptions _retrievalOptions;
    private readonly ImportOptions _importOptions;
    private readonly ILogger<DataProcessingService> _logger;

    public DataProcessingService(
        IDatasetRepository datasets,
        IDatasetIngestionStore ingestion,
        IUploadStagingStore staging,
        IImporterRegistry importers,
        IChunker chunker,
        IEmbeddingGenerator embeddings,
        IUnitOfWork unitOfWork,
        IClock clock,
        IOptions<RetrievalOptions> retrievalOptions,
        IOptions<ImportOptions> importOptions,
        ILogger<DataProcessingService> logger)
    {
        ArgumentNullException.ThrowIfNull(retrievalOptions);
        ArgumentNullException.ThrowIfNull(importOptions);

        _datasets = datasets;
        _ingestion = ingestion;
        _staging = staging;
        _importers = importers;
        _chunker = chunker;
        _embeddings = embeddings;
        _unitOfWork = unitOfWork;
        _clock = clock;
        _retrievalOptions = retrievalOptions.Value;
        _importOptions = importOptions.Value;
        _logger = logger;
    }

    public async Task ProcessAsync(Guid datasetId, CancellationToken cancellationToken)
    {
        var dataset = await _datasets.FindForProcessingAsync(datasetId, cancellationToken).ConfigureAwait(false);
        if (dataset is null)
        {
            // Deleted between enqueue and dequeue. Not an error; just clean up any staged bytes.
            _logger.LogInformation("Dataset {DatasetId} no longer exists; skipping processing.", datasetId);
            await _staging.DeleteAsync(datasetId, cancellationToken).ConfigureAwait(false);
            return;
        }

        try
        {
            dataset.MarkProcessing(_clock.UtcNow);
            await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            var outcome = await RunPipelineAsync(dataset, cancellationToken).ConfigureAwait(false);

            dataset.MarkReady(outcome.RecordCount, outcome.DocumentCount, outcome.ChunkCount, _clock.UtcNow);
            await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            _logger.LogInformation(
                "Dataset {DatasetId} is ready: {DocumentCount} documents, {RecordCount} records, {ChunkCount} chunks.",
                dataset.Id,
                outcome.DocumentCount,
                outcome.RecordCount,
                outcome.ChunkCount);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Host shutdown. Leave the dataset in Processing so it can be retried, and say so.
            _logger.LogWarning("Processing of dataset {DatasetId} was cancelled during shutdown.", dataset.Id);
            throw;
        }
        catch (Exception ex)
        {
            // The user sees a short reason; the details stay in the log.
            var reason = ex is ApplicationErrorException known
                ? known.Message
                : "The file could not be processed. It may be corrupt or in an unexpected format.";

            _logger.LogError(ex, "Processing failed for dataset {DatasetId}.", dataset.Id);

            dataset.MarkFailed(reason, _clock.UtcNow);
            await _unitOfWork.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            // Staged bytes are never needed again, on either path.
            await _staging.DeleteAsync(datasetId, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task<PipelineOutcome> RunPipelineAsync(Dataset dataset, CancellationToken cancellationToken)
    {
        // Re-processing must not append to what a previous run produced.
        await _ingestion.ClearAsync(dataset.Id, cancellationToken).ConfigureAwait(false);

        await using var staged = await _staging.OpenAsync(dataset.Id, cancellationToken).ConfigureAwait(false)
            ?? throw new DataProcessingException("The uploaded file is no longer available. Please import it again.");

        var extension = Path.GetExtension(dataset.OriginalFileName).ToLowerInvariant();
        var importer = _importers.Resolve(extension)
            ?? throw new DataProcessingException($"No importer is registered for '{extension}' files.");

        var imported = await importer.ImportAsync(staged, cancellationToken).ConfigureAwait(false);

        if (imported.Documents.Count == 0)
        {
            throw new DataProcessingException("No readable content was found in the file.");
        }

        foreach (var warning in imported.Warnings)
        {
            _logger.LogInformation("Import warning for dataset {DatasetId}: {Warning}", dataset.Id, warning);
        }

        var totalChunks = 0;
        var ordinal = 0;

        // Learns what this dataset is about as the pipeline runs, so that a later question can be
        // routed to it without the user naming it. Fed here rather than in a second pass, because
        // a second pass would re-read everything the streaming design exists to avoid.
        var profile = new DatasetProfileAccumulator();

        foreach (var importedDocument in imported.Documents)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var document = Document.Create(
                Guid.CreateVersion7(),
                dataset.Id,
                importedDocument.Title,
                dataset.OriginalFileName,
                importedDocument.PageCount,
                ordinal++);

            await _ingestion.AddDocumentAsync(document, cancellationToken).ConfigureAwait(false);

            profile.AddDocument(importedDocument);

            var drafts = _chunker.Chunk(importedDocument);
            if (drafts.Count == 0)
            {
                continue;
            }

            if (totalChunks + drafts.Count > _importOptions.MaxChunksPerDataset)
            {
                throw new DataProcessingException(
                    $"This file produces more than the {_importOptions.MaxChunksPerDataset:N0} chunk limit for a single dataset. " +
                    "Please split it into smaller files.");
            }

            totalChunks += await EmbedAndStoreAsync(dataset.Id, document.Id, drafts, profile, cancellationToken)
                .ConfigureAwait(false);
        }

        if (totalChunks == 0)
        {
            throw new DataProcessingException("The file was read successfully but contained no usable text.");
        }

        ApplyProfile(dataset, profile);

        return new PipelineOutcome(imported.RecordCount, imported.Documents.Count, totalChunks);
    }

    /// <summary>
    /// Embeds and persists chunks in batches so peak memory stays proportional to the batch
    /// size rather than to the file.
    /// </summary>
    private async Task<int> EmbedAndStoreAsync(
        Guid datasetId,
        Guid documentId,
        IReadOnlyList<ChunkDraft> drafts,
        DatasetProfileAccumulator profile,
        CancellationToken cancellationToken)
    {
        var stored = 0;

        foreach (var batch in drafts.Chunk(_retrievalOptions.EmbeddingBatchSize))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var chunks = new List<DocumentChunk>(batch.Length);
            foreach (var draft in batch)
            {
                chunks.Add(DocumentChunk.Create(
                    Guid.CreateVersion7(),
                    datasetId,
                    documentId,
                    draft.Text,
                    draft.Sequence,
                    draft.PageNumber,
                    draft.RowNumber,
                    draft.SectionTitle));
            }

            var vectors = await _embeddings
                .GenerateBatchAsync([.. chunks.Select(c => c.Content)], cancellationToken)
                .ConfigureAwait(false);

            if (vectors.Count != chunks.Count)
            {
                throw new DataProcessingException("The embedding step returned an unexpected number of vectors.");
            }

            for (var i = 0; i < chunks.Count; i++)
            {
                chunks[i].AssignEmbedding(vectors[i], _embeddings.ModelId);
            }

            profile.AddChunks([.. chunks.Select(c => c.Content)], vectors);

            await _ingestion.AddChunksAsync(chunks, cancellationToken).ConfigureAwait(false);
            stored += chunks.Count;
        }

        return stored;
    }

    /// <summary>
    /// Stores what was learned about the dataset.
    /// </summary>
    /// <remarks>
    /// Failure here is never allowed to fail the import. The dataset is fully usable without a
    /// profile - routing simply falls back to considering it alongside the others rather than
    /// being able to choose it deliberately - and losing a successfully parsed, chunked and
    /// embedded file over a profiling defect would be an absurd trade.
    /// </remarks>
    private void ApplyProfile(Dataset dataset, DatasetProfileAccumulator profile)
    {
        try
        {
            dataset.SetProfile(profile.Build(_embeddings.ModelId, _clock.UtcNow), _clock.UtcNow);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex,
                "Could not build a content profile for dataset {DatasetId}. It remains searchable, "
                    + "but questions will not be routed to it automatically.",
                dataset.Id);
        }
    }

    private sealed record PipelineOutcome(int RecordCount, int DocumentCount, int ChunkCount);
}

/// <summary>A pipeline failure whose message is safe to show the user.</summary>
public sealed class DataProcessingException(string message)
    : ApplicationErrorException(ApplicationErrorCodes.ImportFailed, message);
