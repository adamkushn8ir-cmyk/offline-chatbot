using Chatbot.Application.Analysis;
using Chatbot.Application.Authentication;
using Chatbot.Application.Chat;
using Chatbot.Application.Chunking;
using Chatbot.Application.Configuration;
using Chatbot.Application.Conversations;
using Chatbot.Application.Datasets;
using Chatbot.Application.Retrieval;
using Chatbot.Application.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Chatbot.Application;

/// <summary>
/// Registers the use cases. Everything here depends only on abstractions, so this method
/// works unchanged against real Infrastructure or against test doubles.
/// </summary>
public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddOptions<ChatOptions>()
            .BindConfiguration(ChatOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<RetrievalOptions>()
            .BindConfiguration(RetrievalOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<ImportOptions>()
            .BindConfiguration(ImportOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<RoutingOptions>()
            .BindConfiguration(RoutingOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddScoped<IChatService, ChatService>();
        services.AddScoped<IRetrievalService, RetrievalService>();
        services.AddScoped<IDatasetRouter, DatasetRouter>();
        services.AddScoped<IDatasetCalculator, DatasetCalculator>();
        services.AddScoped<IConversationService, ConversationService>();
        services.AddScoped<IDatasetService, DatasetService>();
        services.AddScoped<IDatasetImportService, DatasetImportService>();
        services.AddScoped<IDataProcessingService, DataProcessingService>();
        services.AddScoped<IAuthenticationService, AuthenticationService>();

        // Stateless and driven entirely by options - one instance is enough.
        services.AddSingleton<IChunker, TextChunker>();

        return services;
    }
}
