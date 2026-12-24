using Chatbot.Api.Configuration;
using Chatbot.Api.Contracts;
using Chatbot.Application.Common;
using Chatbot.Application.Configuration;
using Chatbot.Application.Datasets;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Chatbot.Api.Controllers;

/// <summary>
/// Dataset upload and management.
/// </summary>
/// <remarks>
/// Upload accepts the file, validates it and returns immediately; parsing, chunking, embedding
/// and indexing happen on a background worker. The client follows progress through
/// <see cref="GetStatusAsync"/> rather than holding a request open for the duration
///.
/// </remarks>
[ApiController]
[Route("api/datasets")]
[Authorize]
[Produces("application/json")]
public sealed class DatasetsController : ControllerBase
{
    private readonly IDatasetService _datasets;
    private readonly IDatasetImportService _import;
    private readonly ImportOptions _importOptions;

    public DatasetsController(
        IDatasetService datasets,
        IDatasetImportService import,
        IOptions<ImportOptions> importOptions)
    {
        ArgumentNullException.ThrowIfNull(importOptions);

        _datasets = datasets;
        _import = import;
        _importOptions = importOptions.Value;
    }

    /// <summary>Lists the signed-in user's datasets.</summary>
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<DatasetDto>>(StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<DatasetDto>>> ListAsync(CancellationToken cancellationToken)
    {
        var datasets = await _datasets.ListAsync(cancellationToken).ConfigureAwait(false);

        return Ok(datasets);
    }

    /// <summary>Returns one dataset.</summary>
    [HttpGet("{datasetId:guid}")]
    [ProducesResponseType<DatasetDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DatasetDto>> GetAsync(Guid datasetId, CancellationToken cancellationToken)
    {
        var dataset = await _datasets.GetAsync(datasetId, cancellationToken).ConfigureAwait(false);

        return Ok(dataset);
    }

    /// <summary>
    /// Returns the current import status. Intended for polling while a dataset is processing.
    /// </summary>
    [HttpGet("{datasetId:guid}/status")]
    [ProducesResponseType<DatasetStatusDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DatasetStatusDto>> GetStatusAsync(
        Guid datasetId,
        CancellationToken cancellationToken)
    {
        var status = await _datasets.GetStatusAsync(datasetId, cancellationToken).ConfigureAwait(false);

        return Ok(status);
    }

    /// <summary>
    /// Uploads a file and queues it for import.
    /// </summary>
    /// <remarks>
    /// Returns 202 rather than 201: the dataset exists, but it is not yet queryable. Saying
    /// "created" would invite the client to treat it as ready.
    /// </remarks>
    /// <response code="202">Accepted and queued. Poll the status endpoint for progress.</response>
    /// <response code="400">The file is empty, of an unsupported type, or its contents do not match its extension.</response>
    /// <response code="409">An identical file has already been imported.</response>
    /// <response code="413">The file exceeds the configured size limit.</response>
    [HttpPost]
    [EnableRateLimiting(RateLimitingOptions.UploadPolicy)]
    [Consumes("multipart/form-data")]
    [ProducesResponseType<DatasetImportResult>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status413PayloadTooLarge)]
    public async Task<ActionResult<DatasetImportResult>> UploadAsync(
        IFormFile file,
        [FromForm] string? name,
        [FromForm] string? description,
        CancellationToken cancellationToken)
    {
        if (file is null || file.Length == 0)
        {
            return BadRequest(new ApiErrorResponse(
                ApplicationErrorCodes.EmptyFile,
                "Select a file to upload.",
                null,
                HttpContext.TraceIdentifier));
        }

        // Checked before the file is buffered anywhere. The validator checks it again and is the
        // authority; this early exit exists so an oversized upload is not first copied to disk
        // only to be rejected.
        if (file.Length > _importOptions.MaxFileSizeInBytes)
        {
            var limitInMegabytes = _importOptions.MaxFileSizeInBytes / (1024d * 1024d);

            return StatusCode(
                StatusCodes.Status413PayloadTooLarge,
                new ApiErrorResponse(
                    ApplicationErrorCodes.FileTooLarge,
                    $"The file exceeds the maximum supported size of {limitInMegabytes:0.#} MB.",
                    null,
                    HttpContext.TraceIdentifier));
        }

        // Buffered to a seekable stream because the pipeline reads it more than once: magic-byte
        // validation, then hashing, then staging. A raw multipart section is forward-only.
        await using var content = file.OpenReadStream();
        await using var seekable = await BufferAsync(content, file.Length, cancellationToken).ConfigureAwait(false);

        var request = new DatasetUploadRequest(
            file.FileName,
            file.ContentType,
            file.Length,
            seekable)
        {
            Name = name,
            Description = description,
        };

        var result = await _import.ImportAsync(request, cancellationToken).ConfigureAwait(false);

        return Accepted($"/api/datasets/{result.DatasetId}/status", result);
    }

    /// <summary>Renames a dataset and updates its description.</summary>
    [HttpPut("{datasetId:guid}")]
    [ProducesResponseType<DatasetDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DatasetDto>> UpdateAsync(
        Guid datasetId,
        [FromBody] UpdateDatasetRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var dataset = await _datasets
            .RenameAsync(datasetId, request.Name, request.Description, cancellationToken)
            .ConfigureAwait(false);

        return Ok(dataset);
    }

    /// <summary>Deletes a dataset along with its documents, chunks and embeddings.</summary>
    [HttpDelete("{datasetId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ApiErrorResponse>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteAsync(Guid datasetId, CancellationToken cancellationToken)
    {
        await _datasets.DeleteAsync(datasetId, cancellationToken).ConfigureAwait(false);

        return NoContent();
    }

    /// <summary>
    /// Copies the upload into a seekable stream, spilling to a temporary file once it is large
    /// enough that holding it in memory would matter.
    /// </summary>
    /// <remarks>
    /// The threshold is deliberately well below the upload limit: several concurrent uploads at
    /// the maximum size would otherwise be held in memory at once. The temporary file is deleted
    /// on close, including when the request faults.
    /// </remarks>
    private static async Task<Stream> BufferAsync(Stream source, long length, CancellationToken cancellationToken)
    {
        const int InMemoryThresholdInBytes = 2 * 1024 * 1024;

        if (length <= InMemoryThresholdInBytes)
        {
            var buffer = new MemoryStream(capacity: (int)length);
            await source.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            buffer.Position = 0;
            return buffer;
        }

        // The name comes from a generated identifier, never from the upload: a client-supplied
        // file name must not reach a path.
        var spillPath = Path.Combine(Path.GetTempPath(), $"chatbot-upload-{Guid.CreateVersion7():N}.tmp");
        var file = new FileStream(
            spillPath,
            new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.ReadWrite,
                Share = FileShare.None,
                Options = FileOptions.Asynchronous | FileOptions.DeleteOnClose,
            });

        try
        {
            await source
                .CopyToAsync(file, cancellationToken)
                .ConfigureAwait(false);

            file.Position = 0;
            return file;
        }
        catch
        {
            await file.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
