using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Chatbot.Infrastructure.Persistence;

/// <summary>
/// Lets the EF Core tooling build the model without starting the API.
/// </summary>
/// <remarks>
/// <para>
/// Migrations are a build-time artefact: generating one needs the shape of the model, not a
/// reachable database. Without this factory the tooling would have to boot the whole API host -
/// which means a database, a signing key and an AI configuration - just to scaffold a SQL script.
/// </para>
/// <para>
/// The connection string here is a placeholder and is never used to connect. It can still be
/// overridden through <c>CHATBOT_DESIGNTIME_CONNECTION</c> for the one case that does need a live
/// database: <c>dotnet ef database update</c> run from a developer machine.
/// </para>
/// </remarks>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<ChatbotDbContext>
{
    private const string ConnectionVariable = "CHATBOT_DESIGNTIME_CONNECTION";

    private const string PlaceholderConnection =
        "Host=localhost;Port=5432;Database=chatbot;Username=postgres";

    public ChatbotDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable(ConnectionVariable);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            connectionString = PlaceholderConnection;
        }

        var options = new DbContextOptionsBuilder<ChatbotDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly(
                typeof(ChatbotDbContext).Assembly.FullName))
            .Options;

        return new ChatbotDbContext(options);
    }
}
