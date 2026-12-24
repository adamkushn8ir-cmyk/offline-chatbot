using Chatbot.Domain.Conversations;
using Chatbot.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Chatbot.Infrastructure.Persistence.Configurations;

internal sealed class ConversationConfiguration : IEntityTypeConfiguration<Conversation>
{
    public void Configure(EntityTypeBuilder<Conversation> builder)
    {
        builder.ToTable("Conversations");
        builder.HasKey(c => c.Id);

        builder.Property(c => c.UserId).IsRequired();
        builder.Property(c => c.Title).IsRequired().HasMaxLength(Conversation.MaxTitleLength);
        builder.Property(c => c.CreatedAt).IsRequired();
        builder.Property(c => c.UpdatedAt).IsRequired();

        // PostgreSQL stores this as uuid[]; it is display state, never an authorisation input.
        builder.Property<IReadOnlyList<Guid>>("ActiveDatasetIds")
            .HasField("_activeDatasetIds")
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .HasColumnName("ActiveDatasetIds");

        builder.HasMany(c => c.Messages)
            .WithOne()
            .HasForeignKey(m => m.ConversationId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Navigation(c => c.Messages)
            .HasField("_messages")
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(c => c.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        // Serves both the ownership filter and the "most recent first" ordering of the
        // conversation list in a single index scan.
        builder.HasIndex(c => new { c.UserId, c.UpdatedAt })
            .IsDescending(false, true)
            .HasDatabaseName("IX_Conversations_UserId_UpdatedAt");
    }
}
