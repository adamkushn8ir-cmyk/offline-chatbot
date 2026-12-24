using Chatbot.Application.Abstractions.Persistence;
using Chatbot.Application.Abstractions.Retrieval;
using Chatbot.Application.Analysis;
using Chatbot.Domain.Datasets;
using Chatbot.UnitTests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Chatbot.UnitTests.Analysis;

/// <summary>
/// Figures worked out from a user's rows. Half of these tests are about refusing: an exact-looking
/// answer to a slightly different question is the worst thing this feature could produce.
/// </summary>
public sealed class DatasetCalculatorTests
{
    private static readonly Guid UserId = Guid.Parse("0195a000-0000-7000-8000-00000000a11c");

    [Theory]
    [InlineData("What did I spend on groceries?", "The total Amount is 106.96, from 2 rows")]
    [InlineData("How much did I spend in total?", "The total Amount is 412.90, from 8 rows")]
    [InlineData("What did I spend on groceries in January?", "The total Amount is 106.96, from 2 rows")]
    [InlineData("How much was the January electricity bill?", "The total Amount is 143.55, from 1 row")]
    [InlineData("What is the average amount for transport?", "The average Amount is 33.45, from 2 rows")]
    [InlineData("What was my most expensive purchase?", "The highest Amount is 143.55, out of 8 rows")]
    [InlineData("What was the highest amount?", "The highest Amount is 143.55, out of 8 rows")]
    [InlineData("What was the lowest amount in January 2026?", "The lowest Amount is 2.90, out of 8 rows")]
    [InlineData("How many utilities rows are there?", "There are 2 matching rows")]
    public async Task Expenses(string question, string? expected) =>
        await AssertAnswerAsync(RoutingCorpus.ExpensesName, RoutingCorpus.ExpensesCsv, question, expected);

    [Theory]
    [InlineData("How far did I run in January?", "The total DistanceKm is 32.1, from 4 rows")]
    [InlineData("How many kilometres did I cycle?", "The total DistanceKm is 28.4, from 1 row")]
    [InlineData("How many runs did I do in January?", "There are 4 matching rows")]
    [InlineData("What was the average distance of my runs?", "The average DistanceKm is 8.03, from 4 rows")]
    // Longest by time or by distance? The file has both, so neither is guessed.
    [InlineData("What was my longest run?", null)]
    public async Task Workouts(string question, string? expected) =>
        await AssertAnswerAsync(RoutingCorpus.WorkoutsName, RoutingCorpus.WorkoutsCsv, question, expected);

    [Fact]
    public async Task Highest_WithATie_ReportsEveryRowThatSharesIt()
    {
        var calculation = await AskAsync(RoutingCorpus.BooksName, RoutingCorpus.BooksCsv, "Which book did I rate highest?");

        Assert.NotNull(calculation);
        Assert.Contains("The highest Rating is 5", calculation.Answer, StringComparison.Ordinal);
        Assert.Contains("3 rows share it", calculation.Answer, StringComparison.Ordinal);
        Assert.Equal([1, 2, 5], calculation.Citations.Select(citation => citation.RowNumber!.Value));
    }

    [Fact]
    public async Task ARelatedWord_IsUsedButSaidOutLoud()
    {
        var calculation = await AskAsync(RoutingCorpus.ExpensesName, RoutingCorpus.ExpensesCsv, "What are my energy costs?");

        Assert.NotNull(calculation);

        // The file never says "energy", so the reader is told what was counted in its place.
        Assert.Contains("taken to mean \"energy\"", calculation.Answer, StringComparison.Ordinal);
        Assert.Contains("191.65", calculation.Answer, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("What did I spend on holidays?")]
    [InlineData("What did I spend last month?")]
    [InlineData("What did I spend on everything except groceries?")]
    [InlineData("How much did I spend per week?")]
    [InlineData("What did I spend the most on?")]
    [InlineData("How much did I spend on groceries and how much on transport?")]
    [InlineData("What did I spend in March?")]
    [InlineData("Who is Priya?")]
    public async Task AQuestionThatCannotBeAnsweredExactly_IsLeftToSearch(string question) =>
        Assert.Null(await AskAsync(RoutingCorpus.ExpensesName, RoutingCorpus.ExpensesCsv, question));

    [Fact]
    public async Task ATotalRowInsideTheData_IsNotCountedAgain()
    {
        const string csv = """
            Item,Amount
            Rent,900
            Food,100
            Total,1000
            """;

        var calculation = await AskAsync("Budget", csv, "What is the total amount?");

        Assert.NotNull(calculation);
        Assert.Contains("The total Amount is 1,000, from 2 rows", calculation.Answer, StringComparison.Ordinal);
        Assert.Contains("already holding a total", calculation.Answer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Spending_InABankExport_IgnoresMoneyComingIn()
    {
        const string csv = """
            Date,Payee,Amount
            2026-01-02,Employer,2000.00
            2026-01-03,Landlord,-900.00
            2026-01-04,Grocer,-50.50
            """;

        var calculation = await AskAsync("Bank", csv, "How much did I spend in January?");

        Assert.NotNull(calculation);
        Assert.Contains("The total Amount is 950.50, from 2 rows", calculation.Answer, StringComparison.Ordinal);
        Assert.Contains("money coming in was left out", calculation.Answer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MixedCurrencies_AreNeverAddedTogether()
    {
        const string csv = """
            Item,Amount
            Train,£40
            Hotel,€120
            """;

        Assert.Null(await AskAsync("Trip", csv, "What is the total amount?"));
    }

    [Theory]
    [InlineData("04/01/2026", "25/01/2026", "2 rows")]
    [InlineData("01/04/2026", "01/25/2026", "2 rows")]
    [InlineData("04/01/2026", "05/01/2026", null)]
    public async Task SlashedDates_AreReadOnlyWhenTheirOrderIsCertain(string first, string second, string? expected)
    {
        var csv = $"Date,Amount\n{first},10\n{second},20\n";

        var calculation = await AskAsync("Bank", csv, "How much did I spend in January?");

        if (expected is null)
        {
            Assert.Null(calculation);
            return;
        }

        Assert.NotNull(calculation);
        Assert.Contains(expected, calculation.Answer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnUnreadableAmount_IsLeftOutAndReported()
    {
        var rows = string.Concat(Enumerable.Range(1, 19).Select(i => $"Item {i},1\n"));

        var calculation = await AskAsync("Shop", "Item,Amount\n" + rows + "Item 20,unknown\n", "What is the total amount?");

        Assert.NotNull(calculation);
        Assert.Contains("The total Amount is 19, from 19 rows", calculation.Answer, StringComparison.Ordinal);
        Assert.Contains("1 row with no readable Amount was left out", calculation.Answer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFileTooLargeToReadWhole_IsNeverPartlyAdded()
    {
        var harness = new Harness("Bank", "Item,Amount\nRent,900\n");
        harness.Rows
            .ReadAllAsync(Arg.Any<Guid>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns((IReadOnlyList<DatasetRow>?)null);

        Assert.Null(await harness.AskAsync("What is the total amount?"));
    }

    [Fact]
    public async Task AnotherUsersDataset_IsNeverRead()
    {
        var harness = new Harness("Bank", "Item,Amount\nRent,900\n");
        harness.Datasets
            .GetQueryableAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns([]);

        Assert.Null(await harness.AskAsync("What is the total amount?"));

        await harness.Rows.DidNotReceiveWithAnyArgs().ReadAllAsync(default, default, default);
    }

    private static Task<DatasetCalculation?> AskAsync(string name, string csv, string question) =>
        new Harness(name, csv).AskAsync(question);

    private static async Task AssertAnswerAsync(string name, string csv, string question, string? expected)
    {
        var calculation = await AskAsync(name, csv, question);

        if (expected is null)
        {
            Assert.Null(calculation);
            return;
        }

        Assert.NotNull(calculation);
        Assert.StartsWith(expected, calculation.Answer, StringComparison.Ordinal);
        Assert.NotEmpty(calculation.Citations);
    }

    private sealed class Harness
    {
        private readonly Guid _datasetId = Guid.CreateVersion7();

        public Harness(string name, string csv)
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

        public Task<DatasetCalculation?> AskAsync(string question) =>
            new DatasetCalculator(Datasets, Rows, TestOptions.Import(), NullLogger<DatasetCalculator>.Instance)
                .TryCalculateAsync(question, [_datasetId], UserId, CancellationToken.None);
    }
}
