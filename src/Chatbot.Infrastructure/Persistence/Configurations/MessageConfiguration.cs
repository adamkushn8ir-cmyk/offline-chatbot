using Chatbot.Domain.Conversations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Chatbot.Infrastructure.Persistence.Configurations;

internal sealed class MessageConfiguration : IEntityTypeConfiguration<Message>
{
    public void Configure(EntityTypeBuilder<Message> builder)
    {
        builder.ToTable("Messages");
        builder.HasKey(m => m.Id);

        // Ids are assigned by the application. Left to its default, EF Core reads a message that
        // already has an id as an existing row, and adding one to a saved conversation is sent as
        // an update that matches nothing.
        builder.Property(m => m.Id).ValueGeneratedNever();

        builder.Property(m => m.ConversationId).IsRequired();
        builder.Property(m => m.Role).IsRequired().HasConversion<string>().HasMaxLength(16);
        builder.Property(m => m.Content).IsRequired().HasMaxLength(Message.MaxContentLength);
        builder.Property(m => m.CreatedAt).IsRequired();
        builder.Property(m => m.ModelUsed).HasMaxLength(120);
        builder.Property(m => m.Mode).HasConversion<string>().HasMaxLength(16);
        builder.Property(m => m.Origin).HasConversion<string>().HasMaxLength(24);

        // Citations are written once with the message and only ever read back whole, so a JSONB
        // column is a better fit than a child table: no join, and no chance of them drifting
        // apart from the answer they belong to.
        builder.OwnsMany(m => m.Citations, citations =>
        {
            citations.ToJson("Citations");
            citations.Property(c => c.DatasetName).HasMaxLength(120);
            citations.Property(c => c.SourceFile).HasMaxLength(300);
            citations.Property(c => c.SectionTitle).HasMaxLength(300);
            citations.Property(c => c.Excerpt).HasMaxLength(500);
        });

        builder.Navigation(m => m.Citations)
            .HasField("_citations")
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(m => new { m.ConversationId, m.CreatedAt })
            .HasDatabaseName("IX_Messages_ConversationId_CreatedAt");
    }
}
