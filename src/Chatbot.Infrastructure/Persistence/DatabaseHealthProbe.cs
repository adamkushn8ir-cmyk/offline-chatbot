using Chatbot.Application.Abstractions.Persistence;
using Microsoft.Extensions.Logging;

namespace Chatbot.Infrastructure.Persistence;

/// <summary>
/// Answers the health endpoint's database question with a real round-trip.
/// </summary>
/// <remarks>
/// A connection failure is the expected negative answer, not an error to propagate: the health
/// endpoint's job is to report it, and letting the exception escape would turn a "degraded"
/// response into a 500. The detail is logged; the caller gets a boolean.
/// </remarks>
internal sealed class DatabaseHealthProbe : IDatabaseHealthProbe
{
    private readonly ChatbotDbContext _dbContext;
    private readonly ILogger<DatabaseHealthProbe> _logger;

    public DatabaseHealthProbe(ChatbotDbContext dbContext, ILogger<DatabaseHealthProbe> logger)
    {
        _dbContext = dbContext;
        _logger = logger;
    }

    public async Task<bool> CanConnectAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _dbContext.Database.CanConnectAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "The database health probe could not reach the database.");
            return false;
        }
    }
}
