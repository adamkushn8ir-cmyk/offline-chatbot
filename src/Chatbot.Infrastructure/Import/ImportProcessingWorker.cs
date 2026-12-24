using System.Threading.Channels;
using Chatbot.Application.Abstractions.Import;
using Chatbot.Application.Datasets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Chatbot.Infrastructure.Import;

/// <summary>
/// In-process queue between the upload endpoint and the processing worker.
/// </summary>
/// <remarks>
/// A bounded channel: if processing falls far enough behind, <see cref="ScheduleAsync"/> waits
/// rather than accumulating an unbounded backlog. That back-pressure is the point - an unbounded
/// queue would trade a visible slowdown for an eventual out-of-memory failure.
/// </remarks>
internal sealed class ChannelImportScheduler : IImportScheduler
{
    /// <summary>
    /// Capacity is generous relative to the work each item represents (a full import takes
    /// seconds to minutes), so the wait path is effectively unreachable in normal use.
    /// </summary>
    private const int Capacity = 1_000;

    private readonly Channel<Guid> _channel = Channel.CreateBounded<Guid>(
        new BoundedChannelOptions(Capacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
        });

    public ChannelReader<Guid> Reader => _channel.Reader;

    public ValueTask ScheduleAsync(Guid datasetId, CancellationToken cancellationToken) =>
        _channel.Writer.WriteAsync(datasetId, cancellationToken);
}

/// <summary>
/// Runs the import pipeline outside the request, one dataset at a time.
/// </summary>
/// <remarks>
/// <para>
/// Sequential by design. Importing is CPU- and memory-heavy (parsing, chunking, embedding), and
/// running several at once on one machine makes every import slower without finishing any sooner.
/// Because the queue is behind <see cref="IImportScheduler"/>, moving to a real out-of-process
/// worker later changes nothing above this class.
/// </para>
/// <para>
/// Each dataset is processed in its own DI scope: the pipeline uses a scoped DbContext, and a
/// single long-lived one would accumulate tracked state across every import the process ever ran.
/// </para>
/// </remarks>
internal sealed class ImportProcessingWorker : BackgroundService
{
    private readonly ChannelImportScheduler _scheduler;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ImportProcessingWorker> _logger;

    public ImportProcessingWorker(
        ChannelImportScheduler scheduler,
        IServiceScopeFactory scopeFactory,
        ILogger<ImportProcessingWorker> logger)
    {
        _scheduler = scheduler;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("The import processing worker has started.");

        await foreach (var datasetId in _scheduler.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            await ProcessAsync(datasetId, stoppingToken).ConfigureAwait(false);
        }
    }

    private async Task ProcessAsync(Guid datasetId, CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();

            var processor = scope.ServiceProvider.GetRequiredService<IDataProcessingService>();
            await processor.ProcessAsync(datasetId, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown. The dataset stays in Processing and the user sees an honest status;
            // rethrowing would be wrong here because it would abandon the rest of the queue.
            _logger.LogInformation(
                "Processing of dataset {DatasetId} was interrupted by shutdown.",
                datasetId);
        }
        catch (Exception ex)
        {
            // The pipeline already records failures on the dataset itself. Anything reaching here
            // is unexpected, and swallowing it is deliberate: one bad dataset must not stop the
            // worker and silently freeze every later import.
            _logger.LogError(ex, "Unhandled error while processing dataset {DatasetId}.", datasetId);
        }
    }
}
