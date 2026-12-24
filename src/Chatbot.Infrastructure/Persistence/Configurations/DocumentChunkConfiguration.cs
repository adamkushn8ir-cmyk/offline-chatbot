using Chatbot.Domain.Datasets;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NpgsqlTypes;

namespace Chatbot.Infrastructure.Persistence.Configurations;

internal sealed class DocumentChunkConfiguration : IEntityTypeConfiguration<DocumentChunk>
{
    /// <summary>
    /// Shadow property holding the PostgreSQL full-text vector. It is a shadow property so the
    /// domain entity stays free of any Npgsql type, while the database still gets a real,
    /// indexed, generated column.
    /// </summary>
    internal const string SearchVectorProperty = "SearchVector";

    /// <summary>Text search configuration used for both indexing and querying; the two must match.</summary>
    internal const string TextSearchConfiguration = "english";

    public void Configure(EntityTypeBuilder<DocumentChunk> builder)
    {
        builder.ToTable("DocumentChunks");
        builder.HasKey(c => c.Id);

        builder.Property(c => c.DatasetId).IsRequired();
        builder.Property(c => c.DocumentId).IsRequired();
        builder.Property(c => c.Content).IsRequired().HasMaxLength(DocumentChunk.MaxContentLength);
        builder.Property(c => c.Sequence).IsRequired();
        builder.Property(c => c.SectionTitle).HasMaxLength(300);
        builder.Property(c => c.EmbeddingModel).HasMaxLength(80);
        builder.Property(c => c.ApproximateTokenCount).IsRequired();

        // Stored as PostgreSQL real[]. Kept on the chunk row so a dataset-scoped query reads
        // text and vector together rather than joining a second table.
        builder.Property(c => c.Embedding).HasColumnType("real[]");

        // Generated and maintained by PostgreSQL, so it can never fall out of step with Content.
        builder.Property<NpgsqlTsVector>(SearchVectorProperty)
            .HasColumnType("tsvector")
            .HasComputedColumnSql(
                $"""to_tsvector('{TextSearchConfiguration}', coalesce("Content", ''))""",
                stored: true);

        // The index that makes dataset isolation cheap: every retrieval filters on DatasetId
        // first, so it leads the composite index.
        builder.HasIndex(c => c.DatasetId).HasDatabaseName("IX_DocumentChunks_DatasetId");

        builder.HasIndex(c => new { c.DocumentId, c.Sequence })
            .HasDatabaseName("IX_DocumentChunks_DocumentId_Sequence");

        // GIN over the generated vector: this is what turns lexical candidate generation into
        // an index lookup instead of a table scan.
        builder.HasIndex(SearchVectorProperty)
            .HasMethod("GIN")
            .HasDatabaseName("IX_DocumentChunks_SearchVector");
    }
}
