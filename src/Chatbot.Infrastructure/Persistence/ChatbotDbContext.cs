using Chatbot.Domain.Conversations;
using Chatbot.Domain.Datasets;
using Chatbot.Domain.Users;
using Microsoft.EntityFrameworkCore;

namespace Chatbot.Infrastructure.Persistence;

/// <summary>
/// The PostgreSQL context. Configuration lives in one <c>IEntityTypeConfiguration</c> per
/// aggregate rather than in <see cref="OnModelCreating"/>, so each entity's mapping,
/// relationships and indexes are readable in isolation.
/// </summary>
public sealed class ChatbotDbContext(DbContextOptions<ChatbotDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();

    public DbSet<Conversation> Conversations => Set<Conversation>();

    public DbSet<Message> Messages => Set<Message>();

    public DbSet<Dataset> Datasets => Set<Dataset>();

    public DbSet<Document> Documents => Set<Document>();

    public DbSet<DocumentChunk> DocumentChunks => Set<DocumentChunk>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ChatbotDbContext).Assembly);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);

        base.ConfigureConventions(configurationBuilder);

        // Every timestamp in the domain is a DateTimeOffset; PostgreSQL stores these as
        // timestamptz, which keeps them unambiguous across time zones.
        configurationBuilder.Properties<DateTimeOffset>().HaveColumnType("timestamptz");
    }
}
