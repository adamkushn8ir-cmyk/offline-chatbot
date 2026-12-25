using System.Globalization;
using System.Text;
using Chatbot.Domain.Datasets;

namespace Chatbot.Application.Analysis;

/// <summary>
/// The three things people look for in a list of payments without knowing what to add up: what
/// they pay every month, what they were charged twice for, and what cost more than it usually does.
/// </summary>
/// <remarks>
/// The same rule governs these as governs the figures: each answer is a statement about the rows
/// that is true by construction, says in its first line exactly what was looked for, and lists the
/// rows it rests on. Nothing here says a charge <em>is</em> a mistake. It says two rows are the same
/// payee, amount and day, and leaves the judgement to the person whose money it is.
/// </remarks>
public sealed partial class DatasetCalculator
{
    private enum PatternKind
    {
        /// <summary>One charge a month, around the same day, for at least three months running.</summary>
        EveryMonth,

        /// <summary>The same payee, the same amount, the same day, more than once.</summary>
        ChargedTwice,

        /// <summary>A charge well above what that payee usually charges.</summary>
        MoreThanUsual,
    }

    /// <summary>
    /// Columns that say who was paid, surest first. A bank's export often has two: a "Name" the bank
    /// tidied up and a "Description" as it came off the card machine. The surer one is used, and two
    /// equally sure ones are not chosen between.
    /// </summary>
    private static readonly HashSet<string>[] PayeeLabels =
    [
        new(StringComparer.Ordinal)
        {
            "merchant", "payee", "vendor", "supplier", "shop", "store", "company", "retailer", "recipient",
            "counterparty", "business", "seller", "provider",
        },
        new(StringComparer.Ordinal) { "name" },
        new(StringComparer.Ordinal) { "description", "narrative", "details", "memo" },
    ];

    /// <summary>Money columns a bank adds that the everyday list of money words does not cover.</summary>
    private static readonly HashSet<string> BankMoneyLabels = new(StringComparer.Ordinal)
    {
        "money", "credit", "withdrawal", "withdrawn", "deposit",
    };

    /// <summary>A column of money leaving, where a file keeps money out and money in apart.</summary>
    private static readonly HashSet<string> OutgoingLabels = new(StringComparer.Ordinal) { "debit", "out", "withdrawal", "withdrawn" };

    /// <summary>Words in a column name that say which currency, and nothing about what the column is.</summary>
    private static readonly HashSet<string> CurrencyWords = new(StringComparer.Ordinal) { "gbp", "usd", "eur", "aud", "cad" };

    private static readonly HashSet<string> PaidOnLabels = new(StringComparer.Ordinal) { "date", "transaction date", "payment date", "paid", "paid on" };

    private static readonly HashSet<string> ChargeWords = new(StringComparer.Ordinal)
    {
        "charged", "charge", "charges", "paid", "pay", "payment", "payments", "billed", "bill", "bills", "debited", "taken",
    };

    private static readonly HashSet<string> RepeatWords = new(StringComparer.Ordinal) { "subscription", "subscriptions", "recurring", "repeating" };

    private static readonly HashSet<string> UnusualWords = new(StringComparer.Ordinal)
    {
        "unusual", "unusually", "odd", "strange", "suspicious", "anomaly", "anomalies", "unexpected", "abnormal",
    };

    /// <summary>Words that narrow a question to part of the file. These answers are about all of it, so such a question is left alone.</summary>
    private static readonly HashSet<string> NarrowingWords = new(StringComparer.Ordinal)
    {
        "january", "february", "march", "april", "may", "june", "july", "august", "september", "october", "november",
        "december", "last", "this", "since", "before", "after", "between", "week", "today", "yesterday", "except",
    };

    private const int MonthsForARegularPayment = 3;

    /// <summary>A regular payment lands within this many days of its usual day.</summary>
    private const int DaysEitherSide = 7;

    private const int ChargesToKnowWhatIsUsual = 4;

    private const string TwiceQuestion = "Was I charged twice?";

    private const string UnusualQuestion = "Anything unusual?";

    private const string EveryMonthQuestion = "What do I pay every month?";

    /// <summary>
    /// What to look for a file by, when a question is one of the three. "Was I charged twice?" names
    /// nothing a file could be recognised from, so the file is found by what it must hold instead:
    /// money paid, or a column saying who it went to. Each is tried by itself, because a file of
    /// payments has one or the other far more often than both under these exact names. A file that
    /// only happens to have a description is ruled out afterwards, by having no payments in it.
    /// </summary>
    internal static string? PaymentRoutingText(string question) => ReadPattern(question) is null ? null : "payments; payee; description";

    /// <summary>
    /// Which of the three is being asked for, or null. A question that could be two of them, or that
    /// narrows to a month or a week, is not guessed at.
    /// </summary>
    private static PatternKind? ReadPattern(string question)
    {
        var words = TableText.Words(question);

        if (words.Count is 0 or > 16 || words.Exists(NarrowingWords.Contains) || words.Exists(word => word.Length == 4 && int.TryParse(word, out _)))
        {
            return null;
        }

        bool Has(HashSet<string> any) => words.Exists(any.Contains);
        bool Pair(string first, params string[] second) => Enumerable.Range(0, words.Count - 1).Any(i => words[i] == first && second.Contains(words[i + 1]));

        var found = new List<PatternKind>();

        if ((words.Contains("twice") && Has(ChargeWords)) || (words.Contains("double") && Has(ChargeWords))
            || words.Exists(word => word is "duplicate" or "duplicates" or "duplicated"))
        {
            found.Add(PatternKind.ChargedTwice);
        }

        if (Has(RepeatWords) || Pair("direct", "debit", "debits") || Pair("standing", "order", "orders")
            || (words.Contains("regular") && Has(ChargeWords))
            || (question.TrimEnd('?', ' ').Equals(EveryMonthQuestion.TrimEnd('?'), StringComparison.OrdinalIgnoreCase)))
        {
            found.Add(PatternKind.EveryMonth);
        }

        if (Has(UnusualWords) || Pair("than", "usual", "normal") || (Pair("the", "ordinary") && words.Contains("out")))
        {
            found.Add(PatternKind.MoreThanUsual);
        }

        return found is [var only] ? only : null;
    }

    /// <summary>One payment, read out of a row.</summary>
    private readonly record struct Payment(int Row, DateOnly Date, string Payee, decimal Amount);

    /// <summary>The payments in a table, or null when who was paid, when, or how much cannot be told for certain.</summary>
    private sealed record Payments(RowTable Table, Dataset Dataset, List<Payment> All, string Symbol, int Places)
    {
        public string Money(decimal value) => Format(value, Places, Symbol);

        public static Payments? TryRead(Dataset dataset, RowTable table)
        {
            var columns = Enumerable.Range(0, table.Columns.Count).ToList();
            var dated = columns.Where(column => table.Dates(column) is not null).ToList();
            var numeric = columns.Where(column => table.IsNumeric(column) && !table.IsIdentifier(column) && !dated.Contains(column)).ToList();
            var text = columns.Where(column => !table.IsNumeric(column) && !dated.Contains(column)).ToList();

            // One of each, or nothing is said: two columns of names could each be "who was paid".
            if (PaidOn(table, dated) is not { } when || HowMuch(table, numeric) is not { } amount || PaidTo(table, text) is not { } payee)
            {
                return null;
            }

            var dates = table.Dates(when)!;
            var read = new List<Payment>();
            var symbols = new HashSet<string>(StringComparer.Ordinal);
            var places = 0;

            for (var row = 0; row < table.Rows.Count; row++)
            {
                var (name, cell) = (table.Cell(row, payee)?.Trim(), table.Cell(row, amount)?.Trim());

                if (table.IsSummaryRow(row) || dates[row] is not { } date || string.IsNullOrEmpty(name)
                    || string.IsNullOrEmpty(cell) || !TableText.TryParseNumber(cell, out var value, out var symbol))
                {
                    continue;
                }

                if (symbol.Length > 0)
                {
                    symbols.Add(symbol);
                }

                places = Math.Max(places, cell.Contains('.', StringComparison.Ordinal) ? cell.Length - cell.LastIndexOf('.') - 1 : 0);
                read.Add(new Payment(row, date, name, value));
            }

            if (symbols.Count > 1 || read.Count == 0)
            {
                return null;
            }

            // A bank's export writes money going out as negative, and money coming in is not a payment.
            // Whichever sign most rows carry is taken as spending, and the rest are left out.
            var outgoing = read.Count(payment => payment.Amount < 0) > read.Count / 2;
            var spent = read
                .Where(payment => outgoing ? payment.Amount < 0 : payment.Amount > 0)
                .Select(payment => payment with { Amount = Math.Abs(payment.Amount) })
                .ToList();

            return spent.Count == 0 ? null : new Payments(table, dataset, spent, symbols.FirstOrDefault() ?? string.Empty, Math.Min(places, 2));
        }

        /// <summary>The column name in plain words, without the currency a bank writes after it.</summary>
        private static string Plain(RowTable table, int column) =>
            string.Join(' ', TableText.Words(table.Columns[column]).Where(word => !CurrencyWords.Contains(word)));

        /// <summary>The day a payment was made. Beside "Date processed", that is the column plainly called "Date".</summary>
        private static int? PaidOn(RowTable table, List<int> dated)
        {
            if (dated is [var only])
            {
                return only;
            }

            return dated.Where(column => PaidOnLabels.Contains(Plain(table, column))).ToList() is [var named] ? named : null;
        }

        /// <summary>
        /// How much was paid. A running balance is money and is never a payment, so it is set aside.
        /// Where money out and money in have a column each, the payments are the one going out; and
        /// beside "Local amount", the column plainly called "Amount" is the one in the account's money.
        /// </summary>
        private static int? HowMuch(RowTable table, List<int> numeric)
        {
            if (numeric is [var only])
            {
                return only;
            }

            var money = numeric
                .Where(column => table.LabelTerms(column) is var terms
                    && (terms.Overlaps(MoneyLabels) || terms.Overlaps(BankMoneyLabels))
                    && !terms.Contains("balance"))
                .ToList();

            if (money.Count <= 1)
            {
                return money.Count == 1 ? money[0] : null;
            }

            if (money.Where(column => table.LabelTerms(column).Overlaps(OutgoingLabels)).ToList() is [var leaving])
            {
                return leaving;
            }

            return money.Where(column => Plain(table, column) == "amount").ToList() is [var named] ? named : null;
        }

        /// <summary>Who was paid: the surest column there is one of. The account's own name is on every row and is nobody paid.</summary>
        private static int? PaidTo(RowTable table, List<int> text)
        {
            var terms = text.ToDictionary(column => column, column =>
            {
                var words = table.LabelTerms(column);

                if (words.Contains("counter") && words.Contains("party"))
                {
                    words.Add("counterparty");
                }

                return words;
            });

            foreach (var labels in PayeeLabels)
            {
                var named = text.Where(column => terms[column].Overlaps(labels) && !terms[column].Contains("account")).ToList();

                if (named.Count > 0)
                {
                    return named.Count == 1 ? named[0] : null;
                }
            }

            return null;
        }

        /// <summary>The payments to each payee, oldest first. "CITY POWER" and "City Power" are one payee.</summary>
        public IEnumerable<(string Name, List<Payment> Charges)> ByPayee() => All
            .GroupBy(payment => payment.Payee, StringComparer.OrdinalIgnoreCase)
            .Select(group => (
                Name: group.GroupBy(payment => payment.Payee, StringComparer.Ordinal).OrderByDescending(spelling => spelling.Count()).First().Key,
                Charges: group.OrderBy(payment => payment.Date).ThenBy(payment => payment.Row).ToList()));
    }

    private static DatasetCalculation? FindPattern(PatternKind kind, Dataset dataset, RowTable table)
    {
        if (Payments.TryRead(dataset, table) is not { } payments)
        {
            return null;
        }

        var answer = kind switch
        {
            PatternKind.EveryMonth => PaidEveryMonth(payments),
            PatternKind.ChargedTwice => ChargedTwice(payments),
            _ => MoreThanUsual(payments),
        };

        // Each of the other two is offered only where it has something to show.
        var others = new List<string>();

        if (kind != PatternKind.EveryMonth && RegularPayments(payments).Count > 0)
        {
            others.Add(EveryMonthQuestion);
        }

        if (kind != PatternKind.ChargedTwice && Repeats(payments).Count > 0)
        {
            others.Add(TwiceQuestion);
        }

        if (kind != PatternKind.MoreThanUsual && AboveUsual(payments).Count > 0)
        {
            others.Add(UnusualQuestion);
        }

        return answer with { FollowUps = others };
    }

    private static decimal Median(IEnumerable<decimal> values)
    {
        var sorted = values.Order().ToList();
        return sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;
    }

    private sealed record Regular(string Name, List<Payment> Charges, decimal Usual, bool SameEachTime, bool StillPaid);

    /// <summary>
    /// Payees charged exactly once a month, with no month missed, within a week of the same day, for
    /// three months or more. It is the timing that makes a payment regular, not the amount: an
    /// electricity bill is a monthly payment in the month it doubles as much as in any other.
    /// </summary>
    private static List<Regular> RegularPayments(Payments payments)
    {
        static int MonthOf(DateOnly date) => date.Year * 12 + date.Month;

        var newest = payments.All.Max(payment => payment.Date);
        var found = new List<Regular>();

        foreach (var (name, charges) in payments.ByPayee())
        {
            var months = charges.Select(charge => MonthOf(charge.Date)).ToList();
            var days = charges.Select(charge => Math.Min(charge.Date.Day, 28)).ToList();
            var usual = Median(charges.Select(charge => charge.Amount));

            if (charges.Count < MonthsForARegularPayment
                || months.Distinct().Count() != months.Count
                || months[^1] - months[0] != months.Count - 1
                || days.Max() - days.Min() > DaysEitherSide)
            {
                continue;
            }

            // Still being paid if it was charged in the file's last month, or is not yet due in it.
            var behind = MonthOf(newest) - months[^1];
            var stillPaid = behind == 0 || (behind == 1 && newest.Day < days.Min());
            var same = charges.Max(charge => charge.Amount) - charges.Min(charge => charge.Amount) <= usual / 100;
            found.Add(new Regular(name, charges, usual, same, stillPaid));
        }

        return [.. found.OrderByDescending(regular => regular.StillPaid).ThenByDescending(regular => regular.Usual).ThenBy(regular => regular.Name, StringComparer.OrdinalIgnoreCase)];
    }

    private static DatasetCalculation PaidEveryMonth(Payments payments)
    {
        var regular = RegularPayments(payments);

        if (regular.Count == 0)
        {
            return Say(payments, "No payee is charged once a month for three months running.", [], "every row", [], listRows: false);
        }

        var current = regular.Where(payment => payment.StillPaid).ToList();
        var rows = regular.SelectMany(payment => payment.Charges).Select(charge => charge.Row).ToList();
        var opening = current.Count > 0
            ? $"Paid every month: {current.Count} found, {payments.Money(current.Sum(payment => payment.Usual))} a month from {Plural(rows.Count, "row")}"
            : $"Paid every month: none now, {regular.Count} stopped from {Plural(rows.Count, "row")}";

        var lines = regular.Select(payment => GroupLine(
            payment.Name + (payment.StillPaid
                ? payment.SameEachTime ? string.Empty : ", varies"
                : $", last paid {CalculationRequest.MonthName(payment.Charges[^1].Date.Month)}"),
            payments.Money(payment.Usual),
            payment.Charges.Count)).ToList();

        return Say(payments, opening, lines, "one charge a month, 3 months or more", rows, listRows: false);
    }

    /// <summary>Sets of rows with the same payee, amount and day. Each set is in file order.</summary>
    private static List<List<Payment>> Repeats(Payments payments) =>
    [
        .. payments.All
            .GroupBy(payment => (Payee: payment.Payee.ToUpperInvariant(), payment.Date, payment.Amount))
            .Where(set => set.Count() > 1)
            .OrderBy(set => set.Key.Date)
            .ThenBy(set => set.Min(payment => payment.Row))
            .Select(set => set.OrderBy(payment => payment.Row).ToList()),
    ];

    private static DatasetCalculation ChargedTwice(Payments payments)
    {
        var repeats = Repeats(payments);

        if (repeats.Count == 0)
        {
            return Say(payments, "No payee was charged the same amount twice on one day.", [], "every row", [], listRows: false);
        }

        // What the second and later charges come to: the money in question if they are mistakes.
        var extra = repeats.Sum(set => set[0].Amount * (set.Count - 1));
        var rows = repeats.SelectMany(set => set).Select(payment => payment.Row).ToList();

        return Say(
            payments,
            $"Charged twice: {payments.Money(extra)} charged again from {Plural(rows.Count, "row")}",
            [],
            "same payee, same amount, same day",
            rows,
            listRows: true);
    }

    /// <summary>
    /// Charges more than half as much again as the payee's usual, and further from it than its
    /// charges normally stray. Only payees with enough charges to have a usual.
    /// </summary>
    private static List<(Payment Charge, string Name, decimal Usual)> AboveUsual(Payments payments)
    {
        var found = new List<(Payment, string, decimal)>();

        foreach (var (name, charges) in payments.ByPayee().Where(payee => payee.Charges.Count >= ChargesToKnowWhatIsUsual))
        {
            var usual = Median(charges.Select(charge => charge.Amount));
            var stray = Median(charges.Select(charge => Math.Abs(charge.Amount - usual)));

            found.AddRange(charges
                .Where(charge => charge.Amount > usual * 1.5m && charge.Amount - usual > stray * 3)
                .Select(charge => (charge, name, usual)));
        }

        return [.. found.OrderBy(item => item.Item1.Date).ThenBy(item => item.Item1.Row)];
    }

    private static DatasetCalculation MoreThanUsual(Payments payments)
    {
        var above = AboveUsual(payments);
        const string looked = "payees with 4 charges or more";

        if (above.Count == 0)
        {
            return Say(payments, "No charge is more than half as much again as its payee's usual.", [], looked, [], listRows: false);
        }

        var over = above.Sum(item => item.Charge.Amount - item.Usual);
        var usuals = above
            .GroupBy(item => item.Name, StringComparer.Ordinal)
            .Select(payee => $"{payee.Key}: usually {payments.Money(payee.First().Usual)}")
            .ToList();

        return Say(
            payments,
            $"More than usual: {payments.Money(over)} over from {Plural(above.Count, "row")}",
            [],
            looked,
            [.. above.Select(item => item.Charge.Row)],
            listRows: true,
            usuals);
    }

    /// <summary>An answer in the same shape as every other: what was found, what was looked at, and the rows.</summary>
    private static DatasetCalculation Say(
        Payments payments,
        string opening,
        List<string> lines,
        string counted,
        List<int> evidence,
        bool listRows,
        List<string>? notes = null)
    {
        var table = payments.Table;
        var builder = new StringBuilder();
        builder.AppendLine(opening).AppendLine();

        if (lines.Count > 0)
        {
            builder.AppendJoin(Environment.NewLine, lines).AppendLine().AppendLine();
        }

        builder.Append("Counted: ").AppendLine(counted);

        foreach (var note in notes ?? [])
        {
            builder.AppendLine(note);
        }

        if (listRows)
        {
            builder.AppendLine();

            foreach (var row in evidence.Take(MaximumListedRows))
            {
                builder.Append("- Row ")
                    .Append(table.Rows[row].RowNumber.ToString(CultureInfo.InvariantCulture))
                    .Append(": ")
                    .AppendLine(table.Rows[row].Content.ReplaceLineEndings("; ").TrimEnd(';', ' '));
            }

            if (evidence.Count > MaximumListedRows)
            {
                builder.AppendLine($"{Plural(evidence.Count - MaximumListedRows, "more row")} not shown");
            }
        }

        return new DatasetCalculation(
            builder.ToString().TrimEnd(),
            payments.Dataset.Name,
            [.. evidence.Take(MaximumCitations).Select(row => Cite(payments.Dataset, table.Rows[row]))]);
    }
}
