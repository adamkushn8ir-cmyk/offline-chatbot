using Chatbot.Application.Abstractions.Ai;
using Chatbot.Application.Abstractions.Import;
using Chatbot.Application.Abstractions.Persistence;
using Chatbot.Application.Abstractions.Retrieval;
using Chatbot.Application.Abstractions.Security;
using Chatbot.Application.Common;
using Chatbot.Infrastructure.Ai;
using Chatbot.Infrastructure.Ai.Embeddings;
using Chatbot.Infrastructure.Ai.Providers;
using Chatbot.Infrastructure.Import;
using Chatbot.Infrastructure.Import.Importers;
using Chatbot.Infrastructure.Persistence;
using Chatbot.Infrastructure.Persistence.Repositories;
using Chatbot.Infrastructure.Retrieval;
using Chatbot.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Chatbot.Infrastructure;

/// <summary>
/// Binds every abstraction the Application layer declares to a concrete implementation.
/// This is the only place the two are connected.
/// </summary>
public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddSingleton<IClock, SystemClock>();

        AddPersistence(services, configuration);
        AddSecurity(services);
        AddAiProviders(services);
        AddImport(services);

        return services;
    }

    private static void AddPersistence(IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException(
                "The 'Postgres' connection string is not configured. See .env.example and docs/DEVELOPMENT.md.");

        services.AddDbContext<ChatbotDbContext>(options =>
        {
            options.UseNpgsql(connectionString, npgsql =>
            {
                // Transient network faults are normal against a containerised or managed
                // database; retrying them here avoids surfacing them as request failures.
                npgsql.EnableRetryOnFailure(maxRetryCount: 3, maxRetryDelay: TimeSpan.FromSeconds(5), null);
                npgsql.MigrationsAssembly(typeof(ChatbotDbContext).Assembly.FullName);
            });
        });

        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IConversationRepository, ConversationRepository>();
        services.AddScoped<IDatasetRepository, DatasetRepository>();
        services.AddScoped<IDatasetIngestionStore, DatasetIngestionStore>();
        services.AddScoped<IChunkSearchIndex, PostgresHybridChunkSearchIndex>();
        services.AddScoped<IDatasetRowReader, DatasetRowReader>();
        services.AddScoped<IDatabaseHealthProbe, DatabaseHealthProbe>();
        services.AddScoped<IDatabaseMigrator, DatabaseMigrator>();
    }

    private static void AddSecurity(IServiceCollection services)
    {
        services.AddOptions<JwtOptions>()
            .BindConfiguration(JwtOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        // Hashing parameters are stateless and the hasher is thread-safe, so one instance serves
        // the whole process rather than being rebuilt per request.
        services.AddSingleton<IPasswordHasher, IdentityPasswordHasher>();
        services.AddSingleton<IAccessTokenIssuer, JwtAccessTokenIssuer>();
    }

    private static void AddAiProviders(IServiceCollection services)
    {
        services.AddOptions<OnlineProviderOptions>()
            .BindConfiguration(OnlineProviderOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<LocalModelOptions>()
            .BindConfiguration(LocalModelOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<ConnectivityOptions>()
            .BindConfiguration(ConnectivityOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        // Connectivity state is process-wide: caching it per request would defeat the cache.
        services.AddHttpClient<IConnectivityMonitor, ConnectivityMonitor>()
            .ConfigureHttpClient((provider, client) =>
            {
                var options = provider.GetRequiredService<IOptions<ConnectivityOptions>>().Value;
                client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
            });

        services.AddHttpClient<LocalModelChatProvider>()
            .ConfigureHttpClient((provider, client) =>
            {
                var options = provider.GetRequiredService<IOptions<LocalModelOptions>>().Value;

                // The trailing slash matters: without it the last path segment of BaseUrl is
                // replaced rather than appended to when a relative request URI is combined.
                var baseUrl = options.BaseUrl.EndsWith('/') ? options.BaseUrl : options.BaseUrl + "/";
                client.BaseAddress = new Uri(baseUrl);
                client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);

                if (!string.IsNullOrWhiteSpace(options.ApiKey))
                {
                    client.DefaultRequestHeaders.Authorization =
                        new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", options.ApiKey);
                }
            });

        services.AddSingleton<ExtractiveOfflineChatProvider>();

        services.AddSingleton<IOnlineChatProvider, AnthropicChatProvider>();
        services.AddScoped<IOfflineChatProvider, CompositeOfflineChatProvider>();
        services.AddScoped<IChatProviderSelector, ChatProviderSelector>();

        // Deterministic and stateless, and the vectors it produces are persisted, so it must be
        // the same implementation for the life of the process.
        services.AddSingleton<IEmbeddingGenerator, LocalHashingEmbeddingGenerator>();
    }

    private static void AddImport(IServiceCollection services)
    {
        // One registration per format. Adding a format means adding a line here and a class -
        // the registry, the validator and the client's format list all follow automatically.
        services.AddSingleton<IDataImporter, CsvImporter>();
        services.AddSingleton<IDataImporter, JsonImporter>();
        services.AddSingleton<IDataImporter, PlainTextImporter>();
        services.AddSingleton<IDataImporter, PdfImporter>();
        services.AddSingleton<IDataImporter, DocxImporter>();
        services.AddSingleton<IDataImporter, XlsxImporter>();

        services.AddSingleton<IImporterRegistry, ImporterRegistry>();
        services.AddSingleton<IFileTypeResolver, FileTypeResolver>();
        services.AddSingleton<IUploadValidator, UploadValidator>();
        services.AddSingleton<IUploadStagingStore, LocalUploadStagingStore>();

        // The scheduler is registered as its concrete type as well, because the worker reads
        // from the same channel instance the scheduler writes to.
        services.AddSingleton<ChannelImportScheduler>();
        services.AddSingleton<IImportScheduler>(provider => provider.GetRequiredService<ChannelImportScheduler>());
        services.AddHostedService<ImportProcessingWorker>();
    }
}
