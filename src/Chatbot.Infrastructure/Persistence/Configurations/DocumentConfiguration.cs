using Chatbot.Domain.Datasets;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Chatbot.Infrastructure.Persistence.Configurations;

internal sealed class DocumentConfiguration : IEntityTypeConfiguration<Document>
{
    public void Configure(EntityTypeBuilder<Document> builder)
    {
        builder.ToTable("Documents");
        builder.HasKey(d => d.Id);

        builder.Property(d => d.DatasetId).IsRequired();
        builder.Property(d => d.Title).IsRequired().HasMaxLength(Document.MaxTitleLength);
        builder.Property(d => d.SourceReference).IsRequired().HasMaxLength(300);
        builder.Property(d => d.Ordinal).IsRequired();

        builder.HasMany(d => d.Chunks)
            .WithOne()
            .HasForeignKey(c => c.DocumentId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Navigation(d => d.Chunks)
            .HasField("_chunks")
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(d => d.DatasetId).HasDatabaseName("IX_Documents_DatasetId");
    }
}
