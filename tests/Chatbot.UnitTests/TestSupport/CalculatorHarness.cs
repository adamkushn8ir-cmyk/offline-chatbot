using Chatbot.Application.Abstractions.Persistence;
using Chatbot.Application.Abstractions.Retrieval;
using Chatbot.Application.Analysis;
using Chatbot.Domain.Datasets;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Chatbot.UnitTests.TestSupport;

/// <summary>
/// One imported CSV file and a calculator to ask about it, on 14 March 2026.
/// </summary>
internal sealed class CalculatorHarness
{
    public static readonly Guid UserId = Guid.Parse("0195a000-0000-7000-8000-00000000a11c");

    private readonly Guid _datasetId = Guid.CreateVersion7();

    public CalculatorHarness(string name, string csv)
    {
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var columns = lines[0].Split(',');
        var documentId = Guid.CreateVersion7();
        var now = new FixedClock().UtcNow;

        var rows = lines.Skip(1)
            .Select((line, index) => new DatasetRow(
                Guid.CreateVersion7(),
                documentId,
                "Table",
                "file.csv",
                index + 1,
                SectionTitle: null,
                string.Join("; ", columns.Zip(line.Split(','), (column, value) => $"{column}: {value}"))))
            .ToList();

        var dataset = Dataset.Create(
            _datasetId,
            UserId,
            name,
            description: null,
            "file.csv",
            SourceFileType.Csv,
            fileSizeBytes: 100,
            contentHash: "hash",
            DatasetContentKind.Records,
            now);

        dataset.SetProfile(DatasetProfile.Create([], columns, [], null, null, rows.Count, now), now);
        dataset.MarkProcessing(now);
        dataset.MarkReady(rows.Count, documentCount: 1, rows.Count, now);

        Datasets
            .GetQueryableAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns([dataset]);
        Rows.ReadAllAsync(_datasetId, Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(rows);
    }

    public IDatasetRepository Datasets { get; } = Substitute.For<IDatasetRepository>();

    public IDatasetRowReader Rows { get; } = Substitute.For<IDatasetRowReader>();

    /// <param name="question">The question to answer.</param>
    /// <param name="earlier">What was asked before it in the same conversation, oldest first.</param>
    public Task<DatasetCalculation?> AskAsync(string question, params string[] earlier) =>
        new DatasetCalculator(Datasets, Rows, new FixedClock(), TestOptions.Import(), NullLogger<DatasetCalculator>.Instance)
            .TryCalculateAsync(question, earlier, [_datasetId], UserId, CancellationToken.None);
}
