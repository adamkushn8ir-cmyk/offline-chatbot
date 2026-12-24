using Chatbot.Application.Abstractions.Import;
using Chatbot.Application.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Chatbot.Infrastructure.Import;

/// <summary>
/// Holds uploaded bytes on local disk between the HTTP request and the background worker.
/// </summary>
/// <remarks>
/// <para>
/// Every path is <c>{StagingDirectory}/{datasetId}.bin</c>. The name comes from a server-generated
/// GUID and nothing else - the user's file name is never part of it - so there is no input a
/// caller could craft to escape the staging directory. The constructed path is still verified to
/// sit under the root before use, because a defence that costs one comparison is worth keeping
/// even when the input is already trusted.
/// </para>
/// <para>
/// The extension is deliberately <c>.bin</c>: staged files are opened as byte streams and never
/// executed, and a neutral extension keeps it that way if the directory is ever browsed or served.
/// </para>
/// </remarks>
internal sealed class LocalUploadStagingStore : IUploadStagingStore
{
    private readonly string _rootPath;
    private readonly ILogger<LocalUploadStagingStore> _logger;

    public LocalUploadStagingStore(IOptions<ImportOptions> options, ILogger<LocalUploadStagingStore> logger)
    {
        ArgumentNullException.ThrowIfNull(options);

        _rootPath = Path.GetFullPath(options.Value.StagingDirectory);
        _logger = logger;

        Directory.CreateDirectory(_rootPath);
    }

    public async Task StoreAsync(Guid datasetId, Stream content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);

        var path = ResolvePath(datasetId);

        var file = new FileStream(
            path,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 81920,
            useAsync: true);

        await using (file.ConfigureAwait(false))
        {
            await content.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
        }
    }

    public Task<Stream?> OpenAsync(Guid datasetId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var path = ResolvePath(datasetId);
        if (!File.Exists(path))
        {
            return Task.FromResult<Stream?>(null);
        }

        Stream stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            useAsync: true);

        return Task.FromResult<Stream?>(stream);
    }

    public Task DeleteAsync(Guid datasetId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var path = ResolvePath(datasetId);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException ex)
        {
            // A leftover staged file wastes disk but breaks nothing, and the caller is usually
            // in a finally block completing a successful import - failing there would be worse.
            _logger.LogWarning(ex, "Could not delete the staged upload for dataset {DatasetId}.", datasetId);
        }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning(ex, "Could not delete the staged upload for dataset {DatasetId}.", datasetId);
        }

        return Task.CompletedTask;
    }

    private string ResolvePath(Guid datasetId)
    {
        if (datasetId == Guid.Empty)
        {
            throw new ArgumentException("A dataset identifier is required.", nameof(datasetId));
        }

        // "N" is 32 hex characters with no separators, so the name contains nothing a filesystem
        // could interpret.
        var path = Path.GetFullPath(Path.Combine(_rootPath, $"{datasetId:N}.bin"));

        if (!path.StartsWith(_rootPath, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The resolved staging path escaped the staging directory.");
        }

        return path;
    }
}
