using Chatbot.Api.Configuration;
using Chatbot.Application.Abstractions.Persistence;
using Microsoft.Extensions.Options;

namespace Chatbot.Api.Extensions;

/// <summary>
/// Startup work that has to happen after the container is built.
/// </summary>
internal static class WebApplicationExtensions
{
    /// <summary>
    /// Applies pending migrations, if the deployment is configured to do so.
    /// </summary>
    /// <remarks>
    /// Migrating on startup is a deliberate trade-off for a single-instance application and is
    /// what lets <c>docker compose up</c> work from a clean checkout. It is controlled by
    /// <see cref="DatabaseOptions.ApplyMigrationsOnStartup"/> and must be turned off wherever
    /// more than one instance can start at once: concurrent migrations against one database are
    /// not safe.
    /// </remarks>
    public static async Task ApplyDatabaseMigrationsAsync(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var options = app.Services.GetRequiredService<IOptions<DatabaseOptions>>().Value;
        if (!options.ApplyMigrationsOnStartup)
        {
            app.Logger.LogInformation(
                "Automatic migration is disabled. Apply migrations with 'dotnet ef database update'.");
            return;
        }

        await using var scope = app.Services.CreateAsyncScope();
        var migrator = scope.ServiceProvider.GetRequiredService<IDatabaseMigrator>();

        await migrator
            .MigrateAsync(TimeSpan.FromSeconds(options.StartupTimeoutSeconds), app.Lifetime.ApplicationStopping)
            .ConfigureAwait(false);
    }
}
