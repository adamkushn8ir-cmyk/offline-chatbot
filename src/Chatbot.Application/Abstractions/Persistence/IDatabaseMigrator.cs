namespace Chatbot.Application.Abstractions.Persistence;

/// <summary>
/// Brings the database schema up to date at startup.
/// </summary>
/// <remarks>
/// Behind an abstraction so the composition root can decide <em>whether</em> to migrate without
/// the API layer taking a dependency on EF Core or on a database provider. Waiting for the
/// database and knowing which migrations are pending are provider concerns and stay in
/// Infrastructure.
/// </remarks>
public interface IDatabaseMigrator
{
    /// <summary>
    /// Waits for the database to accept connections, then applies any pending migrations.
    /// </summary>
    /// <param name="startupTimeout">
    /// How long to wait for the first successful connection. A containerised database is
    /// routinely not ready when the application process starts.
    /// </param>
    /// <param name="cancellationToken">Cancels the wait and the migration.</param>
    /// <exception cref="TimeoutException">The database did not become reachable in time.</exception>
    Task MigrateAsync(TimeSpan startupTimeout, CancellationToken cancellationToken);
}
