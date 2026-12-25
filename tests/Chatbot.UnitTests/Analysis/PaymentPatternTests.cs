using Chatbot.Application.Analysis;
using Chatbot.UnitTests.TestSupport;

namespace Chatbot.UnitTests.Analysis;

/// <summary>
/// What is paid every month, what was charged twice, and what cost more than usual. As with the
/// figures, half of this is about refusing: none of these may be said of rows that do not show it.
/// </summary>
public sealed class PaymentPatternTests
{
    /// <summary>
    /// Five months of spending. A gym and a streaming service at a fixed price, electricity that
    /// varies, a magazine that stopped in March, a grocer several times a month, one dinner charged
    /// twice, and one electricity bill at twice the usual.
    /// </summary>
    private const string Spending = """
        Date,Category,Merchant,Amount
        2026-01-01,Health,Riverside Gym,32.00
        2026-01-03,Subscriptions,StreamBox,9.99
        2026-01-05,Groceries,Corner Market,13.23
        2026-01-10,Utilities,City Power,154.82
        2026-01-12,Subscriptions,Court Monthly,4.50
        2026-01-19,Groceries,Corner Market,22.10
        2026-02-01,Health,Riverside Gym,32.00
        2026-02-03,Subscriptions,StreamBox,9.99
        2026-02-08,Groceries,Corner Market,18.40
        2026-02-10,Utilities,City Power,149.10
        2026-02-12,Subscriptions,Court Monthly,4.50
        2026-02-21,Eating out,Olive & Thyme,27.61
        2026-03-01,Health,Riverside Gym,32.00
        2026-03-03,Subscriptions,StreamBox,9.99
        2026-03-09,Groceries,Corner Market,15.75
        2026-03-11,Utilities,City Power,160.37
        2026-03-12,Subscriptions,Court Monthly,4.50
        2026-04-01,Health,Riverside Gym,32.00
        2026-04-03,Subscriptions,StreamBox,9.99
        2026-04-10,Utilities,City Power,312.40
        2026-04-18,Eating out,Olive & Thyme,41.20
        2026-04-18,Eating out,Olive & Thyme,41.20
        2026-04-25,Groceries,Corner Market,19.95
        2026-05-01,Health,Riverside Gym,32.00
        2026-05-03,Subscriptions,StreamBox,9.99
        2026-05-09,Utilities,City Power,151.66
        2026-05-20,Groceries,Corner Market,12.80
        """;

    private static Task<DatasetCalculation?> Ask(string question, string csv = Spending) => new CalculatorHarness("Spending", csv).AskAsync(question);

    [Theory]
    [InlineData("What are my subscriptions?")]
    [InlineData("Do I have any recurring payments?")]
    [InlineData("What do I pay every month?")]
    [InlineData("List my direct debits")]
    [InlineData("what regular bills do I have")]
    public async Task WhatIsPaidEveryMonth_IsEachPayeeChargedOnceAMonth_WithWhatItUsuallyCosts(string question)
    {
        var found = await Ask(question);

        Assert.NotNull(found);
        Assert.Equal(
            """
            Paid every month: 3 found, 196.81 a month from 18 rows

            - City Power, varies: 154.82 (5 rows)
            - Riverside Gym: 32.00 (5 rows)
            - StreamBox: 9.99 (5 rows)
            - Court Monthly, last paid March: 4.50 (3 rows)

            Counted: one charge a month, 3 months or more
            """.ReplaceLineEndings(),
            found.Answer.ReplaceLineEndings());
        // The grocer is paid every month too, but several times: that is shopping, not a standing charge.
        Assert.DoesNotContain("Corner Market", found.Answer, StringComparison.Ordinal);
        Assert.Equal(18, found.Citations.Count);
        Assert.Equal(["Was I charged twice?", "Anything unusual?"], found.FollowUps);
    }

    [Theory]
    [InlineData("Was I charged twice?")]
    [InlineData("Have I been billed twice for anything?")]
    [InlineData("Any duplicate payments?")]
    [InlineData("is there a double charge")]
    public async Task ChargedTwice_IsTheSamePayeeAmountAndDay_AndSaysWhatTheSecondChargeCameTo(string question)
    {
        var found = await Ask(question);

        Assert.NotNull(found);
        Assert.StartsWith("Charged twice: 41.20 charged again from 2 rows", found.Answer, StringComparison.Ordinal);
        Assert.Contains("Counted: same payee, same amount, same day", found.Answer, StringComparison.Ordinal);
        Assert.Contains("- Row 21: Date: 2026-04-18; Category: Eating out; Merchant: Olive & Thyme; Amount: 41.20", found.Answer, StringComparison.Ordinal);
        Assert.Equal([21, 22], found.Citations.Select(citation => citation.RowNumber!.Value));
        Assert.Equal(["What do I pay every month?", "Anything unusual?"], found.FollowUps);
    }

    [Theory]
    [InlineData("Anything unusual?")]
    [InlineData("Is anything higher than usual?")]
    [InlineData("Are there any odd charges?")]
    [InlineData("anything out of the ordinary")]
    public async Task MoreThanUsual_IsAChargeWellAboveWhatThatPayeeUsuallyCharges(string question)
    {
        var found = await Ask(question);

        Assert.NotNull(found);
        // City Power is usually 154.82 (the middle of its five bills), and April's was 312.40.
        Assert.StartsWith("More than usual: 157.58 over from 1 row", found.Answer, StringComparison.Ordinal);
        Assert.Contains("City Power: usually 154.82", found.Answer, StringComparison.Ordinal);
        Assert.Contains("- Row 20: Date: 2026-04-10; Category: Utilities; Merchant: City Power; Amount: 312.40", found.Answer, StringComparison.Ordinal);
        Assert.Equal([20], found.Citations.Select(citation => citation.RowNumber!.Value));
        // A dinner that cost more the second time is two dinners, not a pattern: three charges are too few to say what is usual.
        Assert.DoesNotContain("Olive", found.Answer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WhereThereIsNothingToFind_ThatIsSaid_AndNothingElseIsOffered()
    {
        const string quiet = """
            Date,Merchant,Amount
            2026-01-05,Corner Market,13.23
            2026-01-19,Corner Market,22.10
            2026-02-08,Hill Street Grocer,18.40
            2026-03-09,Canal Coffee,4.75
            """;

        var monthly = await Ask("What are my subscriptions?", quiet);
        var twice = await Ask("Was I charged twice?", quiet);
        var unusual = await Ask("Anything unusual?", quiet);

        Assert.StartsWith("No payee is charged once a month for three months running.", monthly!.Answer, StringComparison.Ordinal);
        Assert.StartsWith("No payee was charged the same amount twice on one day.", twice!.Answer, StringComparison.Ordinal);
        Assert.StartsWith("No charge is more than half as much again as its payee's usual.", unusual!.Answer, StringComparison.Ordinal);
        Assert.All(new[] { monthly, twice, unusual }, answer => Assert.Empty(answer!.FollowUps));
        Assert.All(new[] { monthly, twice, unusual }, answer => Assert.Empty(answer!.Citations));
    }

    [Theory]
    // A month was missed, so it is not "every month".
    [InlineData("2026-01-03,StreamBox,9.99\n2026-02-03,StreamBox,9.99\n2026-04-03,StreamBox,9.99\n2026-05-03,StreamBox,9.99")]
    // Monthly, but on no particular day: a haircut, not a standing charge.
    [InlineData("2026-01-02,Barber,18.00\n2026-02-19,Barber,18.00\n2026-03-08,Barber,18.00")]
    // Twice in one of the months.
    [InlineData("2026-01-03,StreamBox,9.99\n2026-02-03,StreamBox,9.99\n2026-02-04,StreamBox,9.99\n2026-03-03,StreamBox,9.99")]
    // Only two months so far.
    [InlineData("2026-01-03,StreamBox,9.99\n2026-02-03,StreamBox,9.99")]
    public async Task APayeeThatOnlyLooksRegular_IsNotCalledAMonthlyPayment(string rows)
    {
        var found = await Ask("What are my subscriptions?", "Date,Merchant,Amount\n" + rows);

        Assert.StartsWith("No payee is charged once a month", found!.Answer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ItIsTheTimingThatMakesAPaymentRegular_NotTheAmount()
    {
        var found = await Ask("What are my subscriptions?", "Date,Merchant,Amount\n2026-01-03,Card,20.00\n2026-02-03,Card,95.00\n2026-03-03,Card,310.00");

        Assert.StartsWith("Paid every month: 1 found, 95.00 a month from 3 rows", found!.Answer, StringComparison.Ordinal);
        Assert.Contains("- Card, varies: 95.00 (3 rows)", found.Answer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task APaymentNotYetDueThisMonth_StillCountsAsBeingPaid_AndCurrencyAndSpellingAreKept()
    {
        const string statement = """
            Date,Description,Amount
            2026-01-28,ORBIT MOBILE,£18.00
            2026-02-28,Orbit Mobile,£18.00
            2026-03-28,Orbit Mobile,£18.00
            2026-04-02,Corner Market,£6.10
            """;

        var found = await Ask("What are my subscriptions?", statement);

        // The file ends on 2 April and Orbit is taken on the 28th, so April's has simply not come yet.
        Assert.StartsWith("Paid every month: 1 found, £18.00 a month from 3 rows", found!.Answer, StringComparison.Ordinal);
        Assert.Contains("- Orbit Mobile: £18.00 (3 rows)", found.Answer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InABanksExport_MoneyGoingOutIsNegative_AndMoneyComingInIsNotAPayment()
    {
        const string statement = """
            Date,Description,Amount
            2026-01-25,Acme Payroll,2100.00
            2026-01-28,Orbit Mobile,-18.00
            2026-02-25,Acme Payroll,2100.00
            2026-02-28,Orbit Mobile,-18.00
            2026-03-25,Acme Payroll,2100.00
            2026-03-28,Orbit Mobile,-18.00
            2026-03-29,Corner Market,-6.10
            2026-03-29,Corner Market,-6.10
            """;

        var monthly = await Ask("What are my subscriptions?", statement);
        var twice = await Ask("Was I charged twice?", statement);

        Assert.StartsWith("Paid every month: 1 found, 18.00 a month from 3 rows", monthly!.Answer, StringComparison.Ordinal);
        Assert.DoesNotContain("Payroll", monthly.Answer, StringComparison.Ordinal);
        Assert.StartsWith("Charged twice: 6.10 charged again from 2 rows", twice!.Answer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WhereMoneyOutAndMoneyInHaveAColumnEach_ThePaymentsAreTheOneGoingOut_AndTheBalanceIsNotAPayment()
    {
        // The balance repeats (1,470.00 twice, on one day, beside one payee) and must not be read as
        // a charge made twice. The sort code reads as a date and must not be taken for the day paid.
        const string statement = """
            Transaction Date,Transaction Type,Sort Code,Account Number,Transaction Description,Debit Amount,Credit Amount,Balance
            25/01/2026,BGC,20-11-22,00123456,ACME PAYROLL,,2100.00,2400.00
            28/01/2026,DD,20-11-22,00123456,ORBIT MOBILE,18.00,,2382.00
            25/02/2026,BGC,20-11-22,00123456,ACME PAYROLL,,2100.00,1500.00
            28/02/2026,DD,20-11-22,00123456,ORBIT MOBILE,18.00,,1482.00
            25/03/2026,BGC,20-11-22,00123456,ACME PAYROLL,,2100.00,1500.00
            28/03/2026,DD,20-11-22,00123456,ORBIT MOBILE,18.00,,1482.00
            29/03/2026,DEB,20-11-22,00123456,CORNER MARKET,6.10,,1475.90
            29/03/2026,DEB,20-11-22,00123456,CORNER MARKET,6.10,,1469.80
            30/03/2026,DEB,20-11-22,00123456,HILL STREET GROCER,0.20,,1470.00
            30/03/2026,FPI,20-11-22,00123456,HILL STREET GROCER,,0.20,1470.00
            """;

        var monthly = await Ask("What are my subscriptions?", statement);
        var twice = await Ask("Was I charged twice?", statement);

        Assert.StartsWith("Paid every month: 1 found, 18.00 a month from 3 rows", monthly!.Answer, StringComparison.Ordinal);
        Assert.Contains("- ORBIT MOBILE: 18.00 (3 rows)", monthly.Answer, StringComparison.Ordinal);
        Assert.DoesNotContain("PAYROLL", monthly.Answer, StringComparison.Ordinal);
        Assert.StartsWith("Charged twice: 6.10 charged again from 2 rows", twice!.Answer, StringComparison.Ordinal);
        Assert.Equal([7, 8], twice.Citations.Select(citation => citation.RowNumber));
    }

    [Fact]
    public async Task BesideATidiedNameAndALocalAmount_ThePayeeIsTheName_AndTheMoneyIsTheAccountsOwn()
    {
        // "Local amount" is what the shop charged abroad. Two charges of 10.00 there are 8.61 and 8.74
        // here, which is two different payments and not one made twice.
        const string statement = """
            Date,Time,Type,Name,Category,Amount,Currency,Local amount,Local currency,Description
            2026-01-28,09:14:02,Direct Debit,Orbit Mobile,Bills,-18.00,GBP,-18.00,GBP,ORBIT MOB 4471 DD
            2026-02-28,09:02:41,Direct Debit,Orbit Mobile,Bills,-18.00,GBP,-18.00,GBP,ORBIT MOB 4502 DD
            2026-03-28,09:20:15,Direct Debit,Orbit Mobile,Bills,-18.00,GBP,-18.00,GBP,ORBIT MOB 4533 DD
            2026-03-29,12:40:10,Card payment,Cafe Lumen,Eating out,-8.61,GBP,-10.00,EUR,CAFE LUMEN LISBOA
            2026-03-29,18:05:33,Card payment,Cafe Lumen,Eating out,-8.74,GBP,-10.00,EUR,CAFE LUMEN LISBOA
            2026-03-30,10:00:00,Faster payment,Sam Demo,Income,250.00,GBP,250.00,GBP,FROM SAVINGS
            """;

        var monthly = await Ask("What are my subscriptions?", statement);
        var twice = await Ask("Was I charged twice?", statement);

        // One payee under its tidied name. By the description it would be three, each paid once.
        Assert.StartsWith("Paid every month: 1 found, 18.00 a month from 3 rows", monthly!.Answer, StringComparison.Ordinal);
        Assert.Contains("- Orbit Mobile: 18.00 (3 rows)", monthly.Answer, StringComparison.Ordinal);
        Assert.StartsWith("No payee was charged the same amount twice on one day.", twice!.Answer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACurrencyInTheColumnName_AndTheAccountsOwnNameOnEveryRow_AreSeenForWhatTheyAre()
    {
        const string statement = """
            Date,Counter Party,Reference,Type,Amount (GBP),Balance (GBP),Account Name,Notes
            13/01/2026,StreamBox,SB-1,DIRECT DEBIT,-9.99,990.01,Sam Demo,
            13/02/2026,StreamBox,SB-2,DIRECT DEBIT,-9.99,980.02,Sam Demo,
            13/03/2026,StreamBox,SB-3,DIRECT DEBIT,-9.99,970.03,Sam Demo,
            """;

        var monthly = await Ask("What are my subscriptions?", statement);

        Assert.StartsWith("Paid every month: 1 found, 9.99 a month from 3 rows", monthly!.Answer, StringComparison.Ordinal);
        Assert.Contains("- StreamBox: 9.99 (3 rows)", monthly.Answer, StringComparison.Ordinal);
    }

    [Theory]
    // Nothing says who was paid.
    [InlineData("Date,Category,Amount\n2026-01-03,Fun,9.99\n2026-02-03,Fun,9.99\n2026-03-03,Fun,9.99")]
    // Two columns could each be who was paid, and neither is the surer.
    [InlineData("Date,Merchant,Vendor,Amount\n2026-01-03,StreamBox,Films Ltd,9.99\n2026-02-03,StreamBox,Films Ltd,9.99\n2026-03-03,StreamBox,Films Ltd,9.99")]
    // Two columns could each be how much, and neither is plainly the payment.
    [InlineData("Date,Merchant,Price,Cost\n2026-01-03,StreamBox,9.99,8.00\n2026-02-03,StreamBox,9.99,8.00\n2026-03-03,StreamBox,9.99,8.00")]
    // Two days on each row, and neither is plainly the day it was paid.
    [InlineData("Ordered,Delivered,Merchant,Amount\n2026-01-03,2026-01-05,StreamBox,9.99\n2026-02-03,2026-02-05,StreamBox,9.99\n2026-03-03,2026-03-05,StreamBox,9.99")]
    // No dates.
    [InlineData("Merchant,Amount\nStreamBox,9.99\nStreamBox,9.99\nStreamBox,9.99")]
    // Two currencies.
    [InlineData("Date,Merchant,Amount\n2026-01-03,StreamBox,£9.99\n2026-02-03,StreamBox,$9.99\n2026-03-03,StreamBox,£9.99")]
    public async Task ATableThatDoesNotSayWhoWhenAndHowMuch_IsLeftToSearch(string csv)
    {
        Assert.Null(await Ask("What are my subscriptions?", csv));
        Assert.Null(await Ask("Was I charged twice?", csv));
    }

    [Theory]
    // These answers are about the whole file. A question about part of it is not answered as if it were about all of it.
    [InlineData("Was I charged twice in April?")]
    [InlineData("What subscriptions did I have last year?")]
    [InlineData("Anything unusual since March?")]
    // Two things at once.
    [InlineData("Are any of my subscriptions unusual?")]
    // Not one of the three at all.
    [InlineData("Who is Priya?")]
    public async Task AQuestionThatNarrowsOrAsksTwoThings_IsNotGuessedAt(string question) => Assert.Null(await Ask(question));

    [Fact]
    public async Task AFigureThatCanBeWorkedOut_StillComesFirst()
    {
        // The file has a Subscriptions category, so this is a total, exactly as it was before.
        var total = await Ask("What did I spend on subscriptions?");

        Assert.StartsWith("Total Amount: 63.45 from 8 rows", total!.Answer, StringComparison.Ordinal);
    }
}
