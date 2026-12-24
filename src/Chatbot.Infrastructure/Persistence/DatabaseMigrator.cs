using Chatbot.Application.Abstractions.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Chatbot.Infrastructure.Persistence;

/// <summary>
/// Applies pending EF Core migrations, waiting for the database to come up first.
/// </summary>
/// <remarks>
/// The wait is what makes <c>docker compose up</c> work from a clean checkout: the API container
/// starts while PostgreSQL is still initialising, and a connection failure in the first few
/// seconds is expected rather than exceptional.
/// </remarks>
internal sealed class DatabaseMigrator : IDatabaseMigrator
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

    private readonly ChatbotDbContext _dbContext;
    private readonly ILogger<DatabaseMigrator> _logger;

    public DatabaseMigrator(ChatbotDbContext dbContext, ILogger<DatabaseMigrator> logger)
    {
        _dbContext = dbContext;
        _logger = logger;
    }

    public async Task MigrateAsync(TimeSpan startupTimeout, CancellationToken cancellationToken)
    {
        await WaitForDatabaseAsync(startupTimeout, cancellationToken).ConfigureAwait(false);

        var pending = await _dbContext.Database
            .GetPendingMigrationsAsync(cancellationToken)
            .ConfigureAwait(false);

        var pendingCount = pending.Count();
        if (pendingCount == 0)
        {
            _logger.LogInformation("The database schema is up to date.");
            return;
        }

        _logger.LogInformation("Applying {Count} pending migration(s).", pendingCount);
        await _dbContext.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("The database schema is now up to date.");
    }

    private async Task WaitForDatabaseAsync(TimeSpan startupTimeout, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow.Add(startupTimeout);
        var attempt = 0;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            attempt++;

            var reachable = false;
            try
            {
                reachable = await _dbContext.Database
                    .CanConnectAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (NpgsqlException) when (DateTimeOffset.UtcNow < deadline)
            {
                // Expected while the database container is still starting. Once the deadline
                // passes the exception is allowed through, because at that point it is the
                // most useful description of what is wrong.
            }

            if (reachable)
            {
                return;
            }

            if (DateTimeOffset.UtcNow >= deadline)
            {
                throw new TimeoutException(
                    $"The database was not reachable within {startupTimeout.TotalSeconds:0} seconds. " +
                    "Check the connection string and that PostgreSQL is running.");
            }

            _logger.LogInformation(
                "Waiting for the database to accept connections (attempt {Attempt}).",
                attempt);

            await Task.Delay(RetryDelay, cancellationToken).ConfigureAwait(false);
        }
    }
}
