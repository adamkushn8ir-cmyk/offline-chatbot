using Chatbot.Application.Abstractions.Ai;
using Chatbot.Application.Common;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Chatbot.Infrastructure.Ai;

/// <summary>
/// Server-side connectivity detection.
/// </summary>
/// <remarks>
/// Probes the AI provider's host rather than a generic address: what matters is not "is there a
/// network" but "can we reach the service we need". A captive portal or a firewall that allows
/// DNS but blocks the API is offline for this application's purposes, and only probing the real
/// endpoint detects that.
/// Results are cached and probes are single-flighted, so a burst of concurrent requests costs
/// one probe rather than one each. A failed probe means offline - never an exception.
/// </remarks>
internal sealed class ConnectivityMonitor : IConnectivityMonitor, IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly ConnectivityOptions _options;
    private readonly IClock _clock;
    private readonly ILogger<ConnectivityMonitor> _logger;
    private readonly SemaphoreSlim _probeLock = new(1, 1);

    private volatile bool _isOnline;
    private DateTimeOffset _lastCheckedAt = DateTimeOffset.MinValue;

    public ConnectivityMonitor(
        HttpClient httpClient,
        IOptions<ConnectivityOptions> options,
        IClock clock,
        ILogger<ConnectivityMonitor> logger)
    {
        ArgumentNullException.ThrowIfNull(options);

        _httpClient = httpClient;
        _options = options.Value;
        _clock = clock;
        _logger = logger;
    }

    public bool IsOnline => _isOnline;

    public DateTimeOffset LastCheckedAt => _lastCheckedAt;

    public async Task<bool> IsOnlineAsync(CancellationToken cancellationToken)
    {
        if (_clock.UtcNow - _lastCheckedAt < TimeSpan.FromSeconds(_options.CacheSeconds))
        {
            return _isOnline;
        }

        return await RefreshAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> RefreshAsync(CancellationToken cancellationToken)
    {
        await _probeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // A probe may have completed while this call waited for the lock.
            if (_clock.UtcNow - _lastCheckedAt < TimeSpan.FromSeconds(_options.CacheSeconds))
            {
                return _isOnline;
            }

            var previous = _isOnline;
            _isOnline = await ProbeAsync(cancellationToken).ConfigureAwait(false);
            _lastCheckedAt = _clock.UtcNow;

            if (previous != _isOnline)
            {
                _logger.LogInformation(
                    "Connectivity changed: the application is now {State}.",
                    _isOnline ? "online" : "offline");
            }

            return _isOnline;
        }
        finally
        {
            _probeLock.Release();
        }
    }

    public void Dispose() => _probeLock.Dispose();

    private async Task<bool> ProbeAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(_options.TimeoutSeconds));

        try
        {
            // HEAD is enough to prove reachability and transfers no body. Any HTTP response -
            // including 401, which the probe endpoint returns without credentials - proves the
            // host was reached, which is the only question being asked.
            using var request = new HttpRequestMessage(HttpMethod.Head, _options.ProbeUrl);
            using var response = await _httpClient.SendAsync(request, timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller gave up, not the network. Report the last known state instead of
            // recording a spurious "offline".
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Connectivity probe to {ProbeUrl} failed; treating as offline.", _options.ProbeUrl);
            return false;
        }
    }
}
