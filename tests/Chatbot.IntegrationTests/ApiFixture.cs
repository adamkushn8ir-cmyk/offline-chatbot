using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Hosting;
using Testcontainers.PostgreSql;

namespace Chatbot.IntegrationTests;

/// <summary>
/// Hosts the real API against a real PostgreSQL instance for the duration of a test class.
/// </summary>
/// <remarks>
/// <para>
/// A container rather than an in-memory provider, because the parts most worth testing are the
/// parts an in-memory provider does not have: the generated <c>tsvector</c> column, the GIN
/// index, the full-text query, and the migrations themselves. A test that passes against a fake
/// database says nothing about whether this application works.
/// </para>
/// <para>
/// The background import worker runs inside this host too, so an upload really is processed
/// asynchronously exactly as it is in production.
/// </para>
/// </remarks>
public sealed class ApiFixture : IAsyncLifetime
{
    /// <summary>
    /// Points the suite at an existing PostgreSQL instead of starting a container.
    /// </summary>
    /// <remarks>
    /// A container is the default because it needs no setup and guarantees a clean database. This
    /// escape hatch exists for environments where Docker is unavailable or undesirable - a
    /// developer machine with PostgreSQL already installed, or a CI runner that provides one as a
    /// service. The database must exist and be empty or already migrated; the API migrates it on
    /// start-up either way.
    /// </remarks>
    private const string ExistingDatabaseVariable = "CHATBOT_TEST_POSTGRES";

    private readonly string? _existingConnectionString =
        Environment.GetEnvironmentVariable(ExistingDatabaseVariable);

    private PostgreSqlContainer? _container;
    private WebApplicationFactory<Program>? _factory;
    private string? _stagingDirectory;

    /// <summary>The host under test. Available once <see cref="InitializeAsync"/> has completed.</summary>
    public WebApplicationFactory<Program> Factory =>
        _factory ?? throw new InvalidOperationException("The fixture has not been initialised.");

    public async Task InitializeAsync()
    {
        var connectionString = _existingConnectionString;

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            _container = new PostgreSqlBuilder()
                .WithImage("postgres:17-alpine")
                .WithDatabase("chatbot")
                .WithUsername("chatbot")
                .WithPassword("integration-tests")
                .Build();

            await _container.StartAsync();
            connectionString = _container.GetConnectionString();
        }

        _stagingDirectory = Path.Combine(Path.GetTempPath(), $"chatbot-tests-{Guid.CreateVersion7():N}");

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(Environments.Production);

            // UseSetting rather than ConfigureAppConfiguration: with minimal hosting the
            // composition root reads `builder.Configuration` before the host is built, and only
            // host-level settings are visible that early.
            var settings = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["ConnectionStrings:Postgres"] = connectionString,

                // A throwaway key. Real deployments have no default at all, which is why one
                // has to be supplied even here.
                ["Authentication:Jwt:SigningKey"] = "integration-tests-signing-key-not-used-anywhere-else",

                ["Import:StagingDirectory"] = _stagingDirectory,

                // No API key, so the online provider is never selected. These tests exercise the
                // offline path deliberately: it is the path that must always work.
                ["Ai:Online:Enabled"] = "false",
                ["Ai:Online:ApiKey"] = string.Empty,
                ["Ai:Local:Enabled"] = "false",

                // Points the connectivity probe at an address that fails immediately rather than
                // at the internet, so the suite does not depend on network access.
                ["Ai:Connectivity:ProbeUrl"] = "http://127.0.0.1:1/unreachable",
                ["Ai:Connectivity:TimeoutSeconds"] = "1",

                // Otherwise a class that signs in several times trips the login limiter.
                ["RateLimiting:Enabled"] = "false",

                ["Cors:AllowedOrigins:0"] = "http://localhost:4200",
                ["Database:ApplyMigrationsOnStartup"] = "true",
            };

            foreach (var (key, value) in settings)
            {
                builder.UseSetting(key, value);
            }
        });

        // Forces the host to build and run start-up migrations before the first test.
        using var client = _factory.CreateClient();
        using var response = await client.GetAsync(new Uri("/api/system/health", UriKind.Relative));
        response.EnsureSuccessStatusCode();
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        if (_container is not null)
        {
            await _container.DisposeAsync();
        }

        if (_stagingDirectory is not null && Directory.Exists(_stagingDirectory))
        {
            Directory.Delete(_stagingDirectory, recursive: true);
        }
    }

    /// <summary>An unauthenticated client.</summary>
    public HttpClient CreateClient() => Factory.CreateClient();

    /// <summary>
    /// Registers a new account and returns a client already carrying its bearer token.
    /// </summary>
    /// <remarks>
    /// Each caller gets a distinct address, so tests never share an account and can therefore
    /// run in any order.
    /// </remarks>
    public async Task<AuthenticatedClient> CreateAuthenticatedClientAsync(string label)
    {
        var client = CreateClient();
        var email = $"{label}-{Guid.CreateVersion7():N}@example.test";

        using var response = await client.PostAsJsonAsync(
            new Uri("/api/auth/register", UriKind.Relative),
            new { email, password = "a-sufficiently-long-password", displayName = label });

        response.EnsureSuccessStatusCode();

        var session = await response.Content.ReadFromJsonAsync<RegistrationResponse>()
            ?? throw new InvalidOperationException("Registration returned no body.");

        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", session.AccessToken);

        return new AuthenticatedClient(client, session.UserId, email);
    }

    private sealed record RegistrationResponse(Guid UserId, string Email, string AccessToken);
}

/// <summary>A client with a session attached, plus the identity behind it.</summary>
public sealed record AuthenticatedClient(HttpClient Client, Guid UserId, string Email) : IDisposable
{
    public void Dispose() => Client.Dispose();
}

/// <summary>Shares one container and one host across every test class that needs them.</summary>
/// <remarks>
/// Starting PostgreSQL takes seconds; doing it per class would dominate the suite's runtime.
/// Tests stay independent by using a fresh account each, rather than by resetting the database.
/// </remarks>
[CollectionDefinition(Name)]
public sealed class ApiSuite : ICollectionFixture<ApiFixture>
{
    public const string Name = "api";
}
