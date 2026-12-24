namespace Chatbot.Domain.Conversations;

/// <summary>
/// Provenance for one retrieved chunk that contributed to an answer.
/// </summary>
/// <remarks>
/// A citation is only ever constructed from a chunk the retrieval stage actually returned.
/// Nothing in the system builds one from model output, which is what makes fabricated
/// citations structurally impossible rather than merely discouraged.
/// </remarks>
public sealed record MessageCitation(
    Guid DatasetId,
    string DatasetName,
    Guid DocumentId,
    Guid ChunkId,
    string SourceFile,
    int? PageNumber,
    int? RowNumber,
    string? SectionTitle,
    string Excerpt)
{
    /// <summary>
    /// Renders the citation the way it appears under an answer, e.g.
    /// <c>sales.csv - Row 143</c> or <c>BusinessPlan.pdf - Page 12</c>.
    /// </summary>
    public string ToDisplayString()
    {
        if (PageNumber is { } page)
        {
            return $"{SourceFile} - Page {page}";
        }

        if (RowNumber is { } row)
        {
            return $"{SourceFile} - Row {row}";
        }

        return string.IsNullOrWhiteSpace(SectionTitle)
            ? SourceFile
            : $"{SourceFile} - {SectionTitle}";
    }
}
