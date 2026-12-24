using Chatbot.Application.Abstractions.Retrieval;
using Chatbot.Application.Analysis;
using Chatbot.UnitTests.TestSupport;
using NSubstitute;

namespace Chatbot.UnitTests.Analysis;

/// <summary>
/// Figures worked out from a user's rows. Half of these tests are about refusing: an exact-looking
/// answer to a slightly different question is the worst thing this feature could produce.
/// </summary>
public sealed class DatasetCalculatorTests
{
    [Theory]
    [InlineData("What did I spend on groceries?", "Total Amount: 106.96 from 2 rows")]
    [InlineData("How much did I spend in total?", "Total Amount: 412.90 from 8 rows")]
    [InlineData("What did I spend on groceries in January?", "Total Amount: 106.96 from 2 rows")]
    [InlineData("How much was the January electricity bill?", "Total Amount: 143.55 from 1 row")]
    [InlineData("What is the average amount for transport?", "Average Amount: 33.45 from 2 rows")]
    [InlineData("What was my most expensive purchase?", "Highest Amount: 143.55 from 8 rows")]
    [InlineData("What was the highest amount?", "Highest Amount: 143.55 from 8 rows")]
    [InlineData("What was the lowest amount in January 2026?", "Lowest Amount: 2.90 from 8 rows")]
    [InlineData("How many utilities rows are there?", "2 matching rows")]
    public async Task Expenses(string question, string? expected) =>
        await AssertAnswerAsync(RoutingCorpus.ExpensesName, RoutingCorpus.ExpensesCsv, question, expected);

    [Theory]
    [InlineData("How far did I run in January?", "Total DistanceKm: 32.1 from 4 rows")]
    [InlineData("How many kilometres did I cycle?", "Total DistanceKm: 28.4 from 1 row")]
    [InlineData("How many runs did I do in January?", "4 matching rows")]
    [InlineData("What was the average distance of my runs?", "Average DistanceKm: 8.03 from 4 rows")]
    // Longest by time or by distance? The file has both, so neither is guessed.
    [InlineData("What was my longest run?", null)]
    public async Task Workouts(string question, string? expected) =>
        await AssertAnswerAsync(RoutingCorpus.WorkoutsName, RoutingCorpus.WorkoutsCsv, question, expected);

    [Fact]
    public async Task Highest_WithATie_ReportsEveryRowThatSharesIt()
    {
        var calculation = await AskAsync(RoutingCorpus.BooksName, RoutingCorpus.BooksCsv, "Which book did I rate highest?");

        Assert.NotNull(calculation);
        Assert.Contains("Highest Rating: 5", calculation.Answer, StringComparison.Ordinal);
        Assert.Contains("3 tied", calculation.Answer, StringComparison.Ordinal);
        Assert.Equal([1, 2, 5], calculation.Citations.Select(citation => citation.RowNumber!.Value));
    }

    [Fact]
    public async Task ARelatedWord_IsUsedButSaidOutLoud()
    {
        var calculation = await AskAsync(RoutingCorpus.ExpensesName, RoutingCorpus.ExpensesCsv, "What are my energy costs?");

        Assert.NotNull(calculation);

        // The file never says "energy", so the reader is told what was counted in its place.
        Assert.Contains("(for \"energy\")", calculation.Answer, StringComparison.Ordinal);
        Assert.Contains("191.65", calculation.Answer, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("What did I spend on holidays?")]
    [InlineData("What did I spend last month?")]
    [InlineData("What did I spend on everything except groceries?")]
    [InlineData("How much did I spend per week?")]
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
        Assert.Contains("Total Amount: 1,000 from 2 rows", calculation.Answer, StringComparison.Ordinal);
        Assert.Contains("Left out: 1 total row", calculation.Answer, StringComparison.Ordinal);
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
        Assert.Contains("Total Amount: 950.50 from 2 rows", calculation.Answer, StringComparison.Ordinal);
        Assert.Contains("Left out: 1 row of money coming in", calculation.Answer, StringComparison.Ordinal);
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
        Assert.Contains("Total Amount: 19 from 19 rows", calculation.Answer, StringComparison.Ordinal);
        Assert.Contains("Left out: 1 row with no readable Amount", calculation.Answer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFileTooLargeToReadWhole_IsNeverPartlyAdded()
    {
        var harness = new CalculatorHarness("Bank", "Item,Amount\nRent,900\n");
        harness.Rows
            .ReadAllAsync(Arg.Any<Guid>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns((IReadOnlyList<DatasetRow>?)null);

        Assert.Null(await harness.AskAsync("What is the total amount?"));
    }

    [Fact]
    public async Task AnotherUsersDataset_IsNeverRead()
    {
        var harness = new CalculatorHarness("Bank", "Item,Amount\nRent,900\n");
        harness.Datasets
            .GetQueryableAsync(Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns([]);

        Assert.Null(await harness.AskAsync("What is the total amount?"));

        await harness.Rows.DidNotReceiveWithAnyArgs().ReadAllAsync(default, default, default);
    }

    private static Task<DatasetCalculation?> AskAsync(string name, string csv, string question) =>
        new CalculatorHarness(name, csv).AskAsync(question);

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
}
