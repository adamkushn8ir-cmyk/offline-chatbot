using Chatbot.Api.Contracts;
using Chatbot.Application.Abstractions.Ai;
using Chatbot.Application.Abstractions.Import;
using Chatbot.Application.Abstractions.Persistence;
using Chatbot.Application.Configuration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Chatbot.Api.Controllers;

/// <summary>
/// Connectivity, limits and health.
/// </summary>
/// <remarks>
/// <para>
/// Nothing here reveals configuration. The client learns whether the internet is reachable and
/// what the upload limits are - not which model is configured, where the local inference server
/// lives, or whether an API key is present in any form that could be extracted
///.
/// </para>
/// <para>
/// Offline is reported as a state, not an error. A deployment with no online provider at all is
/// a supported configuration and this endpoint says so plainly, so the UI can present it as
/// normal operation rather than as a fault.
/// </para>
/// </remarks>
[ApiController]
[Route("api/system")]
[Produces("application/json")]
public sealed class SystemController : ControllerBase
{
    private readonly IConnectivityMonitor _connectivity;
    private readonly IChatProviderSelector _providers;
    private readonly IImporterRegistry _importers;
    private readonly IDatabaseHealthProbe _database;
    private readonly ImportOptions _importOptions;
    private readonly ChatOptions _chatOptions;

    public SystemController(
        IConnectivityMonitor connectivity,
        IChatProviderSelector providers,
        IImporterRegistry importers,
        IDatabaseHealthProbe database,
        IOptions<ImportOptions> importOptions,
        IOptions<ChatOptions> chatOptions)
    {
        ArgumentNullException.ThrowIfNull(importOptions);
        ArgumentNullException.ThrowIfNull(chatOptions);

        _connectivity = connectivity;
        _providers = providers;
        _importers = importers;
        _database = database;
        _importOptions = importOptions.Value;
        _chatOptions = chatOptions.Value;
    }

    /// <summary>
    /// Reports connectivity and the limits the client should enforce in its own UI.
    /// </summary>
    /// <remarks>
    /// Requires authentication. The limits are not secret, but an unauthenticated endpoint that
    /// performs a network probe is a free amplification primitive.
    /// </remarks>
    [HttpGet("status")]
    [Authorize]
    [ProducesResponseType<SystemStatusResponse>(StatusCodes.Status200OK)]
    public async Task<ActionResult<SystemStatusResponse>> GetStatusAsync(CancellationToken cancellationToken)
    {
        var internetReachable = await _connectivity.IsOnlineAsync(cancellationToken).ConfigureAwait(false);
        var selection = await _providers.SelectAsync(cancellationToken).ConfigureAwait(false);

        return Ok(new SystemStatusResponse(
            selection.IsOnline,
            internetReachable,
            [.. _importers.SupportedExtensions.Order(StringComparer.Ordinal)],
            _importOptions.MaxFileSizeInBytes,
            _chatOptions.MaxUserMessageLength));
    }

    /// <summary>
    /// Liveness and readiness.
    /// </summary>
    /// <remarks>
    /// Anonymous, because a health check that needs a token is useless to a container runtime.
    /// It therefore returns booleans and nothing else - no versions, no hostnames, no error text.
    /// A failing database yields 503 so an orchestrator can act on it.
    /// </remarks>
    [HttpGet("health")]
    [AllowAnonymous]
    [ProducesResponseType<HealthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<HealthResponse>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<HealthResponse>> GetHealthAsync(CancellationToken cancellationToken)
    {
        var databaseReachable = await _database.CanConnectAsync(cancellationToken).ConfigureAwait(false);

        // Connectivity is reported but never affects the verdict: this application is designed to
        // work with no internet at all, so treating offline as unhealthy would be wrong.
        var isOnline = await _connectivity.IsOnlineAsync(cancellationToken).ConfigureAwait(false);

        var response = new HealthResponse(
            databaseReachable ? "healthy" : "degraded",
            databaseReachable,
            isOnline);

        return databaseReachable
            ? Ok(response)
            : StatusCode(StatusCodes.Status503ServiceUnavailable, response);
    }
}
