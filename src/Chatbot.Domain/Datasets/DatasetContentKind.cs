namespace Chatbot.Domain.Datasets;

/// <summary>
/// Whether a dataset is best described to the user in rows or in documents.
/// Drives the "1,204 records" vs "312 documents" wording in the dataset list.
/// </summary>
public enum DatasetContentKind
{
    /// <summary>Tabular sources: CSV, XLSX, and JSON arrays of objects.</summary>
    Records = 0,

    /// <summary>Prose sources: TXT, PDF, DOCX.</summary>
    Documents = 1,
}
