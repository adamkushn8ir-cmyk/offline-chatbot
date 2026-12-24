namespace Chatbot.UnitTests.TestSupport;

/// <summary>
/// A small, realistic multi-dataset corpus and the questions a real user would ask of it.
/// </summary>
/// <remarks>
/// <para>
/// Automatic routing is only worth having if it is right, and "right" is not something a unit test
/// of a scoring function can establish on its own. This corpus is the shared ground truth: four
/// files a person might plausibly import, and a set of questions whose correct destination is
/// obvious to a human. Routing tests assert against it, so a change to the scoring is measured
/// against behaviour rather than against its own implementation.
/// </para>
/// <para>
/// The awkward cases are deliberate and are the point of the corpus:
/// a question whose vocabulary does not appear in the file it belongs to ("energy costs" versus
/// "electricity bill"), a general-knowledge question that shares words with a dataset, a question
/// about a file that was never imported, and a question that legitimately spans two files.
/// </para>
/// </remarks>
internal static class RoutingCorpus
{
    public const string ExpensesName = "January expenses";
    public const string BooksName = "Reading log";
    public const string LeaseName = "Flat lease";
    public const string WorkoutsName = "Training log";

    /// <summary>Tabular, financial. The most common shape a personal dataset takes.</summary>
    public const string ExpensesCsv = """
        Date,Category,Merchant,Amount,Notes
        2026-01-04,Groceries,Whole Foods,84.21,Weekly shop
        2026-01-07,Transport,Transit Authority,2.90,Subway fare
        2026-01-11,Utilities,City Power,143.55,January electricity bill
        2026-01-15,Dining,Blue Fig Cafe,31.40,Lunch with Priya
        2026-01-19,Groceries,Corner Market,22.75,Milk and bread
        2026-01-23,Subscriptions,Streamly,15.99,Monthly plan
        2026-01-28,Utilities,City Water,48.10,January water bill
        2026-01-30,Transport,Northern Rail,64.00,Return ticket to see Mum
        """;

    /// <summary>Tabular, but about entities rather than money. Tests that routing is not just "numbers".</summary>
    public const string BooksCsv = """
        Title,Author,Year,Rating,Notes
        The Dispossessed,Ursula K. Le Guin,1974,5,Read twice; the ambiguous utopia framing stayed with me
        Piranesi,Susanna Clarke,2020,5,Finished in one sitting on a rainy Sunday
        The Overstory,Richard Powers,2018,4,Slow first hundred pages then extraordinary
        Klara and the Sun,Kazuo Ishiguro,2021,3,Beautiful prose but the ending felt unearned
        A Memory Called Empire,Arkady Martine,2019,5,Best political science fiction in years
        """;

    /// <summary>Prose with headings. Routing must work without column names to lean on.</summary>
    public const string LeaseMarkdown = """
        # Tenancy agreement

        This agreement is between the landlord and the tenant for the property at 14 Alder Court.

        # Rent

        The monthly rent is 1,450 payable on the first day of each month by standing order.
        Rent is reviewed annually and any increase is capped at five per cent.

        # Deposit

        A deposit of 1,740 is held in a government-approved protection scheme. It is returned
        within ten working days of the end of the tenancy, less any deductions for damage.

        # Notice period

        Either party may end this agreement by giving two months written notice. Notice must be
        delivered in writing and takes effect from the first day of the following month.

        # Repairs

        The landlord is responsible for the structure, the boiler and the plumbing. The tenant is
        responsible for replacing light bulbs and for keeping the garden tidy.
        """;

    /// <summary>Shares "Date" and a numeric column with expenses, so routing cannot rely on shape alone.</summary>
    public const string WorkoutsCsv = """
        Date,Activity,DurationMinutes,DistanceKm,Notes
        2026-01-03,Run,32,5.1,Cold and windy along the canal
        2026-01-08,Swim,45,1.5,Slow but steady
        2026-01-12,Run,58,10.2,First double figures since October
        2026-01-17,Cycle,75,28.4,Out to the reservoir and back
        2026-01-21,Run,30,4.8,Easy recovery pace
        2026-01-26,Run,64,12.0,Longest of the month
        """;

    /// <summary>What a routing decision is expected to produce for a question.</summary>
    /// <param name="Question">Exactly as a user would type it.</param>
    /// <param name="ExpectedDatasets">
    /// Dataset names that must appear in the chosen scope. Empty means the question is not about
    /// the user's data at all and nothing should be searched.
    /// </param>
    /// <param name="Rationale">Why this is the right answer, for whoever reads a failure.</param>
    internal sealed record RoutingCase(
        string Question,
        IReadOnlyList<string> ExpectedDatasets,
        string Rationale);

    /// <summary>
    /// Questions whose correct destination a human would not argue about.
    /// </summary>
    public static IReadOnlyList<RoutingCase> Cases { get; } =
    [
        new("How much was the January electricity bill?",
            [ExpensesName],
            "'electricity bill' appears verbatim in a Notes cell."),

        new("What did I spend on groceries in January?",
            [ExpensesName],
            "'Groceries' is a value in the Category column."),

        new("Which book did I rate highest?",
            [BooksName],
            "'book' and 'rate' map onto the Rating column and the dataset name."),

        new("Who wrote Piranesi?",
            [BooksName],
            "A distinctive proper noun that occurs in exactly one dataset."),

        new("How much notice do I have to give to leave the flat?",
            [LeaseName],
            "'notice' is a section heading; 'flat' is in the dataset name."),

        new("How far did I run in January?",
            [WorkoutsName],
            "'run' is a value in the Activity column; distance is a column."),

        new("How much is my deposit and how much do I spend on transport?",
            [LeaseName, ExpensesName],
            "A legitimate two-dataset question; both must be in scope."),

        // The hard one. Nothing in the file says "energy" - the local embedder is lexical, so
        // this only works if routing or query expansion bridges the vocabulary gap.
        new("What are my energy costs?",
            [ExpensesName],
            "Vocabulary mismatch: the file says 'electricity'/'Utilities', the user says 'energy'."),

        // Must not drag in the lease just because it contains the word 'rent'.
        new("What is a mortgage?",
            [],
            "General knowledge. Sharing no distinctive term with any dataset, it must not be routed."),

        new("What does my tax return say about dividends?",
            [],
            "No such dataset was imported. The system must say it looked and found nothing, not invent."),

        new("piranesi?",
            [BooksName],
            "A one-word question. Short queries must still route on a distinctive term."),

        new("Which is my longest run?",
            [WorkoutsName],
            "'run' plus a superlative; belongs to the training log, not to expenses."),

        // Dates in a file are numbers, so a month typed as a word is in none of them.
        new("What did I spend on groceries in May?",
            [ExpensesName],
            "About groceries. The month says when, and no file spells it out."),

        new("When do I get my deposit back?",
            [LeaseName],
            "'deposit' is a section heading; 'back' is just how people ask."),

        new("Which month did I spend the most on utilities?",
            [ExpensesName],
            "About spending on utilities. 'month' and 'most' shape the question."),
    ];

    /// <summary>Every file in the corpus, paired with the dataset name it is imported under.</summary>
    public static IReadOnlyList<(string DatasetName, string FileName, string Content)> Files { get; } =
    [
        (ExpensesName, "expenses.csv", ExpensesCsv),
        (BooksName, "books.csv", BooksCsv),
        (LeaseName, "lease.md", LeaseMarkdown),
        (WorkoutsName, "workouts.csv", WorkoutsCsv),
    ];
}
