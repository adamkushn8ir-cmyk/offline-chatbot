using Chatbot.Domain.Datasets;
using Chatbot.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Chatbot.Infrastructure.Persistence.Configurations;

internal sealed class DatasetConfiguration : IEntityTypeConfiguration<Dataset>
{
    public void Configure(EntityTypeBuilder<Dataset> builder)
    {
        builder.ToTable("Datasets");
        builder.HasKey(d => d.Id);

        builder.Property(d => d.UserId).IsRequired();
        builder.Property(d => d.Name).IsRequired().HasMaxLength(Dataset.MaxNameLength);
        builder.Property(d => d.Description).HasMaxLength(Dataset.MaxDescriptionLength);
        builder.Property(d => d.OriginalFileName).IsRequired().HasMaxLength(300);
        builder.Property(d => d.ContentHash).IsRequired().HasMaxLength(64);
        builder.Property(d => d.FailureReason).HasMaxLength(500);

        // Enums are stored as text: a migration that reorders members can then never silently
        // change the meaning of existing rows, and the table stays readable in psql.
        builder.Property(d => d.FileType).IsRequired().HasConversion<string>().HasMaxLength(16);
        builder.Property(d => d.ContentKind).IsRequired().HasConversion<string>().HasMaxLength(16);
        builder.Property(d => d.ProcessingStatus).IsRequired().HasConversion<string>().HasMaxLength(16);

        builder.Property(d => d.CreatedAt).IsRequired();
        builder.Property(d => d.UpdatedAt).IsRequired();

        // What was learned about the file's content at import, used to decide whether a question
        // is about it. Stored as jsonb rather than as related tables because it is read whole,
        // scored in memory, and never joined or filtered in SQL - a normalised schema would add
        // three tables and buy nothing.
        builder.Property(d => d.Profile)
            .HasColumnName("Profile")
            .HasColumnType("jsonb")
            .IsRequired()
            .HasConversion(
                profile => DatasetProfileMapping.Serialize(profile),
                json => DatasetProfileMapping.Deserialize(json))
            .Metadata.SetValueComparer(new ValueComparer<DatasetProfile>(
                // A profile is immutable and is only ever replaced wholesale by SetProfile, so a
                // reference comparison detects every real change. Comparing structurally would
                // mean re-serialising the whole profile on every SaveChanges to learn nothing.
                (left, right) => ReferenceEquals(left, right),
                profile => profile == null ? 0 : profile.GetHashCode(),
                profile => profile));

        builder.HasMany(d => d.Documents)
            .WithOne()
            .HasForeignKey(doc => doc.DatasetId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Navigation(d => d.Documents)
            .HasField("_documents")
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(d => d.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(d => new { d.UserId, d.CreatedAt })
            .IsDescending(false, true)
            .HasDatabaseName("IX_Datasets_UserId_CreatedAt");

        // Duplicate detection is per user: two people importing the same public file is normal.
        builder.HasIndex(d => new { d.UserId, d.ContentHash })
            .HasDatabaseName("IX_Datasets_UserId_ContentHash");
    }
}
