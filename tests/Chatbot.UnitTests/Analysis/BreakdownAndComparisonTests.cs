using Chatbot.UnitTests.TestSupport;

namespace Chatbot.UnitTests.Analysis;

/// <summary>
/// Figures for groups of rows, for two periods side by side, for a run of months and for amounts
/// past a limit. As with single figures, a question read slightly wrong is worse than one refused.
/// </summary>
public sealed class BreakdownAndComparisonTests
{
    /// <summary>Three months. January 291.76, February 57.05, March 138.10: 486.91 in all.</summary>
    private const string Spending = """
        Date,Category,Merchant,Amount,Notes
        2026-01-04,Groceries,Whole Foods,84.21,Weekly shop
        2026-01-11,Utilities,City Power,143.55,Electricity
        2026-01-30,Transport,Northern Rail,64.00,Return ticket
        2026-02-03,Groceries,Corner Market,22.75,Milk and bread
        2026-02-14,Dining,Blue Fig Cafe,31.40,Lunch with Priya
        2026-02-20,Transport,Transit Authority,2.90,Subway fare
        2026-03-02,Groceries,Whole Foods,90.00,Weekly shop
        2026-03-09,Utilities,City Water,48.10,Water bill
        """;

    [Fact]
    public async Task ByCategory_GivesEveryGroupLargestFirst()
    {
        var answer = await AnswerAsync("What did I spend by category?");

        Assert.StartsWith("Total Amount by Category: 486.91 from 8 rows", answer, StringComparison.Ordinal);
        Assert.Equal(
            ["- Groceries: 196.96 (3 rows)", "- Utilities: 191.65 (2 rows)", "- Transport: 66.90 (2 rows)", "- Dining: 31.40 (1 row)"],
            GroupLines(answer));
    }

    [Theory]
    [InlineData("How much did I spend each month?")]
    [InlineData("What is my total spending per month?")]
    [InlineData("Show spending broken down by month")]
    public async Task ByMonth_GivesTheMonthsInDateOrder(string question)
    {
        var answer = await AnswerAsync(question);

        Assert.StartsWith("Total Amount by month: 486.91 from 8 rows", answer, StringComparison.Ordinal);
        Assert.Equal(
            ["- January: 291.76 (3 rows)", "- February: 57.05 (3 rows)", "- March: 138.10 (2 rows)"],
            GroupLines(answer));
    }

    [Fact]
    public async Task ByMonth_AcrossTwoYears_NamesTheYear()
    {
        const string csv = "Date,Amount\n2025-12-30,10\n2026-01-02,20\n";

        var calculation = await new CalculatorHarness("Bank", csv).AskAsync("What is the total amount by month?");

        Assert.NotNull(calculation);
        Assert.Equal(["- December 2025: 10 (1 row)", "- January 2026: 20 (1 row)"], GroupLines(calculation.Answer));
    }

    [Fact]
    public async Task ByMonth_KeepsARowWithNoDateInView()
    {
        const string csv = "Date,Amount\n2026-01-02,20\n,5\n2026-02-02,30\n";

        var calculation = await new CalculatorHarness("Bank", csv).AskAsync("What is the total amount by month?");

        Assert.NotNull(calculation);
        Assert.StartsWith("Total Amount by month: 55 from 3 rows", calculation.Answer, StringComparison.Ordinal);
        Assert.Contains("- (no date): 5 (1 row)", calculation.Answer, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("What is the average amount by category?", "Average Amount by Category: 60.86 from 8 rows", "- Utilities: 95.83 (2 rows)")]
    [InlineData("How many rows are there per category?", "Rows by Category: 8 from 8 rows", "- Groceries: 3 (3 rows)")]
    [InlineData("What did I spend on groceries by merchant?", "Total Amount by Merchant: 196.96 from 3 rows", "- Whole Foods: 174.21 (2 rows)")]
    [InlineData("What did I spend by category in January?", "Total Amount by Category: 291.76 from 3 rows", "- Utilities: 143.55 (1 row)")]
    public async Task AGrouping_WorksWithEveryKindOfFigureAndFilter(string question, string opening, string firstLine)
    {
        var answer = await AnswerAsync(question);

        Assert.StartsWith(opening, answer, StringComparison.Ordinal);
        Assert.Equal(firstLine, GroupLines(answer)[0]);
    }

    [Theory]
    [InlineData("What did I spend the most on?", "Highest total Amount by Category: Groceries (196.96 of 486.91) from 8 rows")]
    [InlineData("What did I spend the least on?", "Lowest total Amount by Category: Dining (31.40 of 486.91) from 8 rows")]
    [InlineData("Which category did I spend the most on?", "Highest total Amount by Category: Groceries (196.96 of 486.91) from 8 rows")]
    [InlineData("Which merchant did I spend the most at?", "Highest total Amount by Merchant: Whole Foods (174.21 of 486.91) from 8 rows")]
    [InlineData("Which month did I spend the least?", "Lowest total Amount by month: February (57.05 of 486.91) from 8 rows")]
    [InlineData("What did I spend the most on in February?", "Highest total Amount by Category: Dining (31.40 of 57.05) from 3 rows")]
    public async Task TheMost_NamesTheWinningGroup(string question, string opening) =>
        Assert.StartsWith(opening, await AnswerAsync(question), StringComparison.Ordinal);

    [Fact]
    public async Task TheMost_WithATie_SaysSo()
    {
        const string csv = "Category,Amount\nFood,10\nFuel,10\nRent,5\n";

        var calculation = await new CalculatorHarness("Budget", csv).AskAsync("What did I spend the most on?");

        Assert.NotNull(calculation);
        Assert.StartsWith("Highest total Amount by Category: 2 groups tied (10 each of 25)", calculation.Answer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ManyGroups_AreCutOffWithTheRestAddedTogether()
    {
        var csv = "Merchant,Amount\n" + string.Concat(Enumerable.Range(1, 15).Select(i => $"Shop {i},{i}\n"));

        var calculation = await new CalculatorHarness("Bank", csv).AskAsync("What is the total amount by merchant?");

        Assert.NotNull(calculation);
        var lines = GroupLines(calculation.Answer);
        Assert.Equal(12, lines.Count);
        Assert.Equal("- Shop 15: 15 (1 row)", lines[0]);
        Assert.Equal("- Other (4 groups): 10 (4 rows)", lines[^1]);
    }

    [Theory]
    [InlineData("Compare January and February spending", "Total Amount, February against January: 234.71 lower (-80.4%)")]
    [InlineData("What is the difference between February and March spending?", "Total Amount, March against February: 81.05 higher (+142.1%)")]
    [InlineData("January vs March average amount", "Average Amount, March against January: 28.20 lower (-29%)")]
    [InlineData("Compare groceries spending in January and March", "Total Amount, March against January: 5.79 higher (+6.9%)")]
    public async Task Compare_SetsTwoMonthsSideBySide(string question, string opening)
    {
        var answer = await AnswerAsync(question);

        Assert.StartsWith(opening, answer, StringComparison.Ordinal);
        Assert.Equal(2, GroupLines(answer).Count);
    }

    [Fact]
    public async Task Compare_ListsBothFiguresAndWhatWasCounted()
    {
        var answer = await AnswerAsync("Compare January and February spending");

        Assert.Equal(["- January: 291.76 (3 rows)", "- February: 57.05 (3 rows)"], GroupLines(answer));
        Assert.Contains("Counted: January and February", answer, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("What did I spend between January and February?", "Total Amount: 348.81 from 6 rows", "Counted: January to February")]
    [InlineData("What did I spend from February to March?", "Total Amount: 195.15 from 5 rows", "Counted: February to March")]
    [InlineData("What have I spent since February?", "Total Amount: 195.15 from 5 rows", "Counted: since February")]
    [InlineData("What did I spend last month?", "Total Amount: 57.05 from 3 rows", "Counted: February 2026")]
    [InlineData("What did I spend this month?", "Total Amount: 138.10 from 2 rows", "Counted: March 2026")]
    [InlineData("What have I spent this year?", "Total Amount: 486.91 from 8 rows", "Counted: 2026")]
    public async Task ARunOfMonths_IsCountedAndNamed(string question, string opening, string counted)
    {
        var answer = await AnswerAsync(question);

        Assert.StartsWith(opening, answer, StringComparison.Ordinal);
        Assert.Contains(counted, answer, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("How many amounts were over 50?", "4 matching rows", "Amount over 50")]
    [InlineData("What is the total of amounts under 30?", "Total Amount: 25.65 from 2 rows", "Amount under 30")]
    [InlineData("What is the total of amounts of at least 90?", "Total Amount: 233.55 from 2 rows", "Amount at least 90")]
    [InlineData("How much did I spend on groceries of more than £50?", "Total Amount: 174.21 from 2 rows", "Amount over 50")]
    public async Task ALimit_NarrowsTheRowsAndIsSaidBack(string question, string opening, string counted)
    {
        var answer = await AnswerAsync(question);

        Assert.StartsWith(opening, answer, StringComparison.Ordinal);
        Assert.Contains(counted, answer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Median_IsTheMiddleValue()
    {
        Assert.StartsWith("Median Amount: 56.05 from 8 rows", await AnswerAsync("What is the median amount?"), StringComparison.Ordinal);
        Assert.StartsWith("Median Amount: 84.21 from 3 rows", await AnswerAsync("What is the median amount for groceries?"), StringComparison.Ordinal);
    }

    [Theory]
    // No column or date to group by.
    [InlineData("How much did I spend per week?")]
    [InlineData("What did I spend by colour?")]
    // "Shop" is not a column, and is not swapped for one that is.
    [InlineData("Which shop did I spend the most at?")]
    // Three periods, or the same one twice, is not a comparison of two.
    [InlineData("Compare January, February and March spending")]
    [InlineData("Compare January and January spending")]
    // April has no rows. That may mean nothing was spent, or that April is not in the file.
    [InlineData("Compare March and April spending")]
    // Two limits make a range, which is not read.
    [InlineData("What is the total of amounts over 20 and under 100?")]
    // Words that look like the supported ones, used another way.
    [InlineData("How much was my last purchase?")]
    [InlineData("What did I spend last week?")]
    [InlineData("What did I spend before March?")]
    [InlineData("What did I spend the most and the least on?")]
    [InlineData("What was the highest amount compared between January and March?")]
    public async Task AQuestionReadOnlyInPart_IsRefused(string question) =>
        Assert.Null(await new CalculatorHarness("Spending", Spending).AskAsync(question));

    [Fact]
    public async Task SinceAMonth_WithSeveralYearsInTheFile_IsNotGuessed()
    {
        const string csv = "Date,Amount\n2025-06-01,10\n2026-06-01,20\n";

        Assert.Null(await new CalculatorHarness("Bank", csv).AskAsync("What is the total amount since March?"));
        Assert.NotNull(await new CalculatorHarness("Bank", csv).AskAsync("What is the total amount since March 2026?"));
    }

    [Theory]
    [InlineData("And in February?", "Total Amount: 22.75 from 1 row")]
    [InlineData("What about transport?", "Total Amount: 64.00 from 1 row")]
    [InlineData("and the average?", "Average Amount: 84.21 from 1 row")]
    [InlineData("How about March", "Total Amount: 90.00 from 1 row")]
    [InlineData("in February", "Total Amount: 22.75 from 1 row")]
    public async Task AFollowUp_KeepsWhatItDoesNotMention(string followUp, string opening)
    {
        var calculation = await new CalculatorHarness("Spending", Spending)
            .AskAsync(followUp, "What did I spend on groceries in January?");

        Assert.NotNull(calculation);
        Assert.StartsWith(opening, calculation.Answer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FollowUps_BuildOnEachOther()
    {
        var calculation = await new CalculatorHarness("Spending", Spending).AskAsync(
            "And by month?",
            "What did I spend on groceries in January?",
            "What about transport?",
            "And this year?");

        Assert.NotNull(calculation);
        Assert.StartsWith("Total Amount by month: 66.90 from 2 rows", calculation.Answer, StringComparison.Ordinal);
        Assert.Contains("\"transport\"", calculation.Answer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AQuestionThatSaysHowToCountButNotWhat_CarriesOnFromTheLastOne()
    {
        var harness = new CalculatorHarness("Spending", Spending);

        // Neither names groceries, or even spending.
        var compared = await harness.AskAsync("Compare February and March", "What did I spend on groceries?");
        var average = await harness.AskAsync("What is the average?", "What did I spend on groceries?");

        Assert.NotNull(compared);
        Assert.StartsWith("Total Amount, March against February: 67.25 higher (+295.6%)", compared.Answer, StringComparison.Ordinal);
        Assert.NotNull(average);
        Assert.StartsWith("Average Amount: 65.65 from 3 rows", average.Answer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AComparison_AfterARanking_ComparesTotals()
    {
        var calculation = await new CalculatorHarness("Spending", Spending)
            .AskAsync("Compare February and March", "What did I spend the most on?", "And by month?");

        Assert.NotNull(calculation);
        Assert.StartsWith("Total Amount, March against February: 81.05 higher (+142.1%)", calculation.Answer, StringComparison.Ordinal);
    }

    [Theory]
    // Nothing to follow.
    [InlineData("And in February?")]
    // The conversation moved on between the question and the follow-up.
    [InlineData("And in February?", "What did I spend on groceries in January?", "Who is Priya?")]
    // Not a follow-up at all, just a short message.
    [InlineData("thanks", "What did I spend on groceries in January?")]
    [InlineData("ok", "What did I spend on groceries in January?")]
    // A new subject. One row mentions Priya, and its amount is not the answer to this.
    [InlineData("Who is Priya?", "How much did I spend in total?")]
    [InlineData("Priya", "How much did I spend in total?")]
    [InlineData("And who is Priya?", "How much did I spend in total?")]
    public async Task AFollowUp_WithNothingToFollow_IsNotACalculation(string message, params string[] earlier) =>
        Assert.Null(await new CalculatorHarness("Spending", Spending).AskAsync(message, earlier));

    [Fact]
    public async Task AWholeQuestion_AfterAnother_StartsAgain()
    {
        var calculation = await new CalculatorHarness("Spending", Spending)
            .AskAsync("What is the total amount?", "What did I spend on groceries in January?");

        Assert.NotNull(calculation);
        Assert.StartsWith("Total Amount: 486.91 from 8 rows", calculation.Answer, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("How much did I spend in total?", new[] { "And by month?", "And by category?", "And the average?" })]
    [InlineData("What did I spend on groceries?", new[] { "And by month?", "And the average?" })]
    [InlineData("What did I spend in January?", new[] { "And by category?", "And the average?" })]
    [InlineData("What did I spend by category?", new[] { "And by month?", "And the average?" })]
    [InlineData("What did I spend each month?", new[] { "And by category?", "And the average?" })]
    [InlineData("What is the average amount?", new[] { "And by month?", "And by category?", "And the total?" })]
    [InlineData("What did I spend the most on?", new[] { "And by month?" })]
    public async Task EverySuggestedFollowUp_IsOneThatGetsAnswered(string question, string[] expected)
    {
        var harness = new CalculatorHarness("Spending", Spending);
        var calculation = await harness.AskAsync(question);

        Assert.NotNull(calculation);
        Assert.Equal(expected, calculation.FollowUps);

        foreach (var suggestion in calculation.FollowUps)
        {
            Assert.NotNull(await harness.AskAsync(suggestion, question));
        }
    }

    [Fact]
    public async Task ASpendingBreakdown_OfABankExport_LeavesOutMoneyComingIn()
    {
        const string csv = """
            Date,Type,Amount
            2026-01-02,Salary,2000.00
            2026-01-03,Rent,-900.00
            2026-01-04,Food,-50.50
            2026-01-09,Food,-20.00
            """;

        var calculation = await new CalculatorHarness("Bank", csv).AskAsync("What did I spend the most on?");

        Assert.NotNull(calculation);
        Assert.StartsWith("Highest total Amount by Type: Rent (900.00 of 970.50) from 3 rows", calculation.Answer, StringComparison.Ordinal);
        Assert.Contains("Left out: 1 row of money coming in", calculation.Answer, StringComparison.Ordinal);
    }

    private static async Task<string> AnswerAsync(string question)
    {
        var calculation = await new CalculatorHarness("Spending", Spending).AskAsync(question);

        Assert.NotNull(calculation);
        Assert.NotEmpty(calculation.Citations);
        return calculation.Answer;
    }

    private static List<string> GroupLines(string answer) =>
        [.. answer.Split('\n', StringSplitOptions.TrimEntries).Where(line => line.StartsWith("- ", StringComparison.Ordinal))];
}
