namespace Chatbot.Application.Abstractions.Retrieval;

/// <summary>
/// Reads the rows of one tabular dataset in full.
/// </summary>
/// <remarks>
/// Search returns the closest few rows, which is right for quoting and wrong for arithmetic: a
/// total that omits the rows search missed looks authoritative and is false. Calculations read
/// everything through this interface instead. Like search, it cannot be asked for more than one
/// named dataset, so there is no way to express "every row the application holds".
/// </remarks>
public interface IDatasetRowReader
{
    /// <summary>
    /// Returns every row of the dataset in file order, or null when it has more than
    /// <paramref name="maximumRows"/> - a partial read is never returned as if it were complete.
    /// </summary>
    Task<IReadOnlyList<DatasetRow>?> ReadAllAsync(
        Guid datasetId,
        int maximumRows,
        CancellationToken cancellationToken);
}

/// <summary>One stored row, with the provenance needed to cite it.</summary>
public sealed record DatasetRow(
    Guid ChunkId,
    Guid DocumentId,
    string DocumentTitle,
    string SourceFile,
    int RowNumber,
    string? SectionTitle,
    string Content);
