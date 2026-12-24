using Chatbot.Application.Text;

namespace Chatbot.Application.Analysis;

internal enum CalculationKind
{
    Sum,
    Average,
    Highest,
    Lowest,
    Count,
    Median,
}

/// <summary>What sort of quantity the wording implies, when it names no column.</summary>
internal enum Measure
{
    Unspecified,
    Money,
    Distance,
    Duration,
}

/// <summary>Which group a question is after, when it asks where the most or least went.</summary>
internal enum Ranking
{
    None,
    Most,
    Least,
}

/// <summary>A month, a year, or a month of a year.</summary>
internal sealed record Period(int? Month, int? Year)
{
    public string Name => string.Join(" ", new[]
    {
        Month is { } month ? CalculationRequest.MonthName(month) : null,
        Year?.ToString(System.Globalization.CultureInfo.InvariantCulture),
    }.Where(part => part is not null));
}

/// <summary>A run of months, both ends included. "Since March" has no end and is marked open.</summary>
internal sealed record MonthRange(int From, int To, bool Open)
{
    public bool Contains(int month) => From <= To ? month >= From && month <= To : month >= From || month <= To;
}

/// <summary>"Over 50", "at least 100", "under 20".</summary>
internal sealed record Threshold(bool Above, bool Inclusive, decimal Value)
{
    public bool Allows(decimal value) => Above
        ? (Inclusive ? value >= Value : value > Value)
        : (Inclusive ? value <= Value : value < Value);

    public string Words => (Above, Inclusive) switch
    {
        (true, false) => "over",
        (true, true) => "at least",
        (false, false) => "under",
        _ => "at most",
    };
}

/// <summary>
/// The calculation a question asks for, read from its wording.
/// </summary>
/// <remarks>
/// Reading is deliberately strict. Any qualifier this class does not understand - "last week",
/// "except", "trend" - makes the whole question unreadable rather than being ignored, because
/// ignoring it would produce an exact-looking answer to a different question. A qualifier it does
/// understand counts only where it was actually read: "last month" is a date, "my last purchase"
/// is not.
/// </remarks>
internal sealed partial record CalculationRequest(
    CalculationKind Kind,
    Measure Measure,
    bool IsSpending,
    int? Month,
    int? Year,
    IReadOnlyList<string> Terms,
    string? CountedNoun)
{
    /// <summary>Every word asked, across a question and its follow-ups, for matching column names.</summary>
    public IReadOnlyList<string> Words { get; init; } = [];

    /// <summary>"By category", "per month": the word after it, still to be matched to a column.</summary>
    public string? GroupWord { get; init; }

    public Ranking Ranking { get; init; }

    /// <summary>"Which merchant ...": the noun asked for, which may or may not be a column.</summary>
    public string? WhichNoun { get; init; }

    public MonthRange? Range { get; init; }

    /// <summary>Exactly two periods to set side by side, or none.</summary>
    public IReadOnlyList<Period> Compare { get; init; } = [];

    public Threshold? Threshold { get; init; }

    /// <summary>
    /// The question as the words that say what it is about, for choosing which file to look in.
    /// "Since" and "compare" say how to count, and would otherwise pull towards any file that
    /// happens to use them. So would "by month", which says how to split the answer. The months
    /// and years themselves stay: two files may differ only by those.
    /// </summary>
    public string RoutingText { get; init; } = string.Empty;

    /// <summary>True when the question says how to count but not what: no column, no subject, no unit.</summary>
    public bool IsBare => Terms.Count == 0 && !IsSpending && Measure == Measure.Unspecified;

    private static readonly HashSet<string> UnsupportedQualifiers = new(StringComparer.Ordinal)
    {
        "last", "previous", "next", "recent", "recently", "latest", "earliest", "first", "yesterday", "today",
        "tomorrow", "ago", "week", "weeks", "weekend", "weekly", "daily", "since", "until", "before", "after",
        "between", "during", "except", "excluding", "without", "not", "never", "other", "than", "under", "over",
        "above", "below", "per", "each", "every", "by", "versus", "vs", "compare", "compared", "difference",
        "percent", "percentage", "proportion", "change", "changed", "trend", "increase", "decrease", "or",
        "mode", "rank", "second", "third", "quarter", "why", "predict", "forecast", "fewer", "greater",
        "exceeding",
    };

    private static readonly HashSet<string> AverageWords = new(StringComparer.Ordinal) { "average", "mean" };

    private static readonly HashSet<string> MedianWords = new(StringComparer.Ordinal) { "median", "typical" };

    private static readonly HashSet<string> CompareWords = new(StringComparer.Ordinal)
    {
        "compare", "compared", "versus", "vs", "difference",
    };

    private static readonly HashSet<string> HighestWords = new(StringComparer.Ordinal)
    {
        "highest", "largest", "biggest", "greatest", "longest", "maximum", "max", "best", "top", "dearest", "priciest",
    };

    private static readonly HashSet<string> LowestWords = new(StringComparer.Ordinal)
    {
        "lowest", "smallest", "cheapest", "shortest", "minimum", "min", "worst",
    };

    private static readonly HashSet<string> TotalWords = new(StringComparer.Ordinal)
    {
        "total", "totals", "sum", "altogether",
    };

    private static readonly HashSet<string> SpendingWords = new(StringComparer.Ordinal)
    {
        "spend", "spent", "spending", "cost", "costs", "costing", "pay", "paid", "paying",
    };

    private static readonly HashSet<string> MoneyWords = new(StringComparer.Ordinal)
    {
        "expensive", "cheapest", "dearest", "priciest", "money", "earn", "earned",
    };

    /// <summary>Words that shape the request or carry no meaning on their own, so never narrow the rows.</summary>
    private static readonly HashSet<string> Scaffolding = new(StringComparer.Ordinal)
    {
        "a", "an", "am", "as", "at", "be", "did", "do", "does", "for", "go", "has", "have", "i", "if", "in", "is",
        "it", "me", "my", "of", "on", "s", "so", "to", "up", "us", "we", "was", "were", "what", "whats", "which",
        "who", "how", "much", "many", "far", "long", "most", "least", "give", "show", "find", "calculate", "work",
        "add", "adds", "went", "gone", "going", "number", "month", "year", "done", "file", "data", "across",
        "all", "and", "rows", "row", "records", "record", "entries", "entry", "ever", "overall",
        "broken", "down", "breakdown", "split", "grouped", "where", "the", "with", "against",
    };

    private static readonly string[] MonthNames =
    [
        "january", "february", "march", "april", "may", "june", "july", "august", "september", "october",
        "november", "december",
    ];

    public static CalculationRequest? TryParse(string question, DateOnly today)
    {
        if (Reading.Of(question, today) is not { } reading || IsSeveralQuestions(question, reading.Words))
        {
            return null;
        }

        if (ReadKind(reading) is not { } read)
        {
            return null;
        }

        var (kind, ranking) = read;

        // Two periods can be set side by side, or the rows split into groups, but not both at
        // once: the answer would be a table, and this gives one figure per line.
        if (reading.Compare.Count > 0 && (reading.GroupWord is not null || ranking != Ranking.None
            || kind is CalculationKind.Highest or CalculationKind.Lowest))
        {
            return null;
        }

        var words = reading.Words;

        return new CalculationRequest(
            kind,
            ReadMeasure(words),
            words.Any(SpendingWords.Contains),
            reading.Month,
            reading.Year,
            reading.Terms(),
            kind == CalculationKind.Count ? WordAfter(words, "many") : null)
        {
            Words = words,
            RoutingText = reading.RoutingText(),
            GroupWord = reading.GroupWord ?? (ranking != Ranking.None && reading.WhichNoun is "month" or "year" ? reading.WhichNoun : null),
            Ranking = ranking,
            WhichNoun = reading.WhichNoun,
            Range = reading.Range,
            Compare = reading.Compare,
            Threshold = reading.Threshold,
        };
    }

    /// <summary>
    /// Reads a message that only makes sense after an earlier question: "and in June?", "what about
    /// transport?", "by month?". Whatever it does not mention is carried over.
    /// </summary>
    public static CalculationRequest? TryParseFollowUp(CalculationRequest previous, string message, DateOnly today)
    {
        var lead = FollowUpLead().Match(message);

        if (Reading.Of(message[lead.Length..], today) is not { } reading
            || IsSeveralQuestions(message, reading.Words)
            || (lead.Value.Trim().Length == 0 && reading.Words.Count > 8))
        {
            return null;
        }

        var kind = ReadKind(reading);
        var terms = reading.Terms();
        var hasPeriod = (reading.Month ?? reading.Year) is not null || reading.Range is not null || reading.Compare.Count > 0;

        if (kind is null && !hasPeriod && reading.GroupWord is null && reading.Threshold is null && terms.Count == 0)
        {
            return null;
        }

        // "Who is Priya?" straight after a total is a new subject, not the total for Priya. Words
        // that narrow the rows are taken from a follow-up only when it is worded as one, and never
        // from a question about a person, a place, a time or a reason.
        if (reading.Words.Any(word => word is "who" or "whom" or "whose" or "why" or "when" or "where")
            || (terms.Count > 0 && lead.Value.Trim().Length == 0))
        {
            return null;
        }

        // "What about transport?" swaps what the rows are narrowed to. It reads as a kind of its
        // own only when it says one outright.
        var saysKind = kind is not null && HasKindWord(reading.Words);
        var compare = hasPeriod ? reading.Compare : previous.Compare;
        var merged = previous with
        {
            Kind = saysKind ? kind!.Value.Kind : previous.Kind,
            Ranking = saysKind ? kind!.Value.Ranking : compare.Count > 0 ? Ranking.None : previous.Ranking,
            Month = hasPeriod ? reading.Month : previous.Month,
            Year = hasPeriod ? reading.Year : previous.Year,
            Range = hasPeriod ? reading.Range : previous.Range,
            Compare = compare,
            GroupWord = compare.Count > 0 ? null : reading.GroupWord ?? previous.GroupWord,
            Threshold = reading.Threshold ?? previous.Threshold,
            Terms = terms.Count > 0 ? terms : previous.Terms,
            Words = [.. previous.Words.Concat(reading.Words).Distinct(StringComparer.Ordinal)],
            RoutingText = previous.RoutingText + " " + reading.RoutingText(),
            CountedNoun = saysKind && kind!.Value.Kind == CalculationKind.Count ? WordAfter(reading.Words, "many") : previous.CountedNoun,
        };

        if (merged.Compare.Count > 0 && (merged.Ranking != Ranking.None
            || merged.Kind is CalculationKind.Highest or CalculationKind.Lowest))
        {
            return null;
        }

        return merged;
    }

    /// <summary>
    /// Follows a conversation's questions in order and returns what the newest one asks for, with
    /// everything earlier ones left standing. Null when it is not a calculation.
    /// </summary>
    public static CalculationRequest? Resolve(IReadOnlyList<string> earlier, string question, DateOnly today) =>
        Resolve(earlier, question, today, out _);

    /// <param name="continues">True when the question only makes sense as a follow-up to an earlier one.</param>
    public static CalculationRequest? Resolve(IReadOnlyList<string> earlier, string question, DateOnly today, out bool continues)
    {
        CalculationRequest? standing = null;

        // Anything that is not a calculation means the conversation moved on, and nothing is left
        // to build on.
        foreach (var asked in earlier)
        {
            standing = Step(standing, asked, today, out _);
        }

        return Step(standing, question, today, out continues);
    }

    private static CalculationRequest? Step(CalculationRequest? standing, string asked, DateOnly today, out bool continues)
    {
        var whole = TryParse(asked, today);

        // "And the average?" and "Compare March and April" each read as a question of their own,
        // about every row of some file. After another question they plainly carry it on: the first
        // is worded that way, and the second never says what it is comparing.
        if (standing is not null
            && (whole is null || whole.IsBare || StartsLikeAFollowUp(asked))
            && TryParseFollowUp(standing, asked, today) is { } carried)
        {
            continues = true;
            return carried;
        }

        continues = false;
        return whole;
    }

    private static bool StartsLikeAFollowUp(string message)
    {
        var lead = FollowUpLead().Match(message);
        return lead.Value.Trim().Length > 0 && TableText.Words(message[lead.Length..]).Count <= 6;
    }

    private static bool HasKindWord(List<string> words) =>
        words.Any(AverageWords.Contains) || words.Any(MedianWords.Contains) || words.Any(HighestWords.Contains)
        || words.Any(LowestWords.Contains) || words.Any(TotalWords.Contains) || Follows(words, "how", "many")
        || words.Contains("most") || words.Contains("least");

    public static string MonthName(int month) =>
        char.ToUpperInvariant(MonthNames[month - 1][0]) + MonthNames[month - 1][1..];

    private static bool IsRequestWord(string word) =>
        AverageWords.Contains(word) || MedianWords.Contains(word) || HighestWords.Contains(word) || LowestWords.Contains(word)
        || TotalWords.Contains(word) || SpendingWords.Contains(word) || MoneyWords.Contains(word);

    private static (CalculationKind Kind, Ranking Ranking)? ReadKind(Reading reading)
    {
        var words = reading.Words;
        var highest = words.Any(HighestWords.Contains) || Follows(words, "most", "expensive");
        var lowest = words.Any(LowestWords.Contains) || Follows(words, "least", "expensive");
        var most = words.Contains("most") && !Follows(words, "most", "expensive");
        var least = words.Contains("least") && !Follows(words, "least", "expensive");
        var average = words.Any(AverageWords.Contains);
        var median = words.Any(MedianWords.Contains);

        var asksForSum = words.Any(TotalWords.Contains)
            || words.Any(SpendingWords.Contains)
            || Follows(words, "how", "much")
            || Follows(words, "how", "far")
            || Follows(words, "how", "long");

        if (most || least)
        {
            // "What did I spend the most on?" compares groups of rows. That is only clear when the
            // question is about an amount added up, and says nothing else about highs and lows.
            return (most && least) || highest || lowest || average || median || !asksForSum
                ? null
                : (CalculationKind.Sum, most ? Ranking.Most : Ranking.Least);
        }

        if (highest && lowest)
        {
            return null;
        }

        if (average || median)
        {
            return highest || lowest || (average && median)
                ? null
                : (average ? CalculationKind.Average : CalculationKind.Median, Ranking.None);
        }

        if (highest)
        {
            return (CalculationKind.Highest, Ranking.None);
        }

        if (lowest)
        {
            return (CalculationKind.Lowest, Ranking.None);
        }

        if (Follows(words, "how", "many"))
        {
            return (CalculationKind.Count, Ranking.None);
        }

        return asksForSum || reading.Compare.Count > 0 || reading.GroupWord is not null
            ? (CalculationKind.Sum, Ranking.None)
            : null;
    }

    private static Measure ReadMeasure(List<string> words)
    {
        if (Follows(words, "how", "far") || words.Contains("distance"))
        {
            return Measure.Distance;
        }

        if (Follows(words, "how", "long"))
        {
            return Measure.Duration;
        }

        return Follows(words, "how", "much") || words.Any(SpendingWords.Contains) || words.Any(MoneyWords.Contains)
            ? Measure.Money
            : Measure.Unspecified;
    }

    /// <summary>The month a word names, or 0. "May" is a month only where the caller says so.</summary>
    private static int MonthOf(string word)
    {
        var index = Array.FindIndex(MonthNames, name =>
            name == word || (word.Length == 3 && name.StartsWith(word, StringComparison.Ordinal)) || (word == "sept" && name == "september"));
        return index + 1;
    }

    private static int? YearOf(string word) =>
        word.Length == 4 && int.TryParse(word, out var value) && value is >= 1900 and <= 2100 ? value : null;

    private static bool IsSeveralQuestions(string question, List<string> words) =>
        question.Contains(';', StringComparison.Ordinal)
        || question.TrimEnd('?', ' ').Contains('?', StringComparison.Ordinal)
        || words.Count(word => word is "how" or "what" or "which" or "who") > 1;

    private static bool Follows(List<string> words, string first, string second)
    {
        for (var i = 0; i + 1 < words.Count; i++)
        {
            if (words[i] == first && words[i + 1] == second)
            {
                return true;
            }
        }

        return false;
    }

    private static string? WordAfter(List<string> words, string word)
    {
        var index = words.IndexOf(word);
        return index >= 0 && index + 1 < words.Count ? words[index + 1] : null;
    }

    [System.Text.RegularExpressions.GeneratedRegex(
        @"^\s*(?:(?:ok|okay|thanks|great)[,.!]?\s+)?(?:(?:and|then|now|also|but)\b[, ]*)?(?:(?:what|how)\s+about|same\s+(?:for|but)|just)?\s*",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex FollowUpLead();

    [System.Text.RegularExpressions.GeneratedRegex(
        @"\b(?<word>over|above|exceeding|more\s+than|greater\s+than|higher\s+than|under|below|less\s+than|fewer\s+than|lower\s+than|at\s+least|at\s+most)\s+(?<currency>[£$€¥])?(?<number>\d[\d,]*(?:\.\d+)?)(?![\d/-])",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex ThresholdPattern();

    /// <summary>
    /// One message taken apart: its dates, grouping and limits lifted out, and what is left over.
    /// </summary>
    private sealed class Reading
    {
        private bool[] _used = [];

        public List<string> Words { get; private set; } = [];

        public int? Month { get; private set; }

        public int? Year { get; private set; }

        public MonthRange? Range { get; private set; }

        public IReadOnlyList<Period> Compare { get; private set; } = [];

        public string? GroupWord { get; private set; }

        public string? WhichNoun { get; private set; }

        public Threshold? Threshold { get; private set; }

        /// <summary>Null when the message holds a qualifier that was not understood.</summary>
        public static Reading? Of(string text, DateOnly today)
        {
            var reading = new Reading();

            if (ThresholdPattern().Match(text) is { Success: true } limit)
            {
                var word = limit.Groups["word"].Value.ToLowerInvariant();
                var number = decimal.Parse(
                    limit.Groups["number"].Value.Replace(",", string.Empty, StringComparison.Ordinal),
                    System.Globalization.CultureInfo.InvariantCulture);

                var below = word[0] is 'u' or 'b' or 'l' or 'f' || word.EndsWith("most", StringComparison.Ordinal);

                reading.Threshold = new Threshold(!below, word.StartsWith("at", StringComparison.Ordinal), number);

                text = text.Remove(limit.Index, limit.Length);

                // One limit can be applied with certainty. A second is a range, which is not read.
                if (ThresholdPattern().IsMatch(text))
                {
                    return null;
                }
            }

            reading.Words = TableText.Words(text);
            reading._used = new bool[reading.Words.Count];

            if (reading.Words.Count == 0)
            {
                return reading.Threshold is null ? null : reading;
            }

            reading.ReadRelativeDates(today);

            if (!reading.ReadComparison() || !reading.ReadRange())
            {
                return null;
            }

            reading.ReadGrouping();
            reading.ReadSingleDate();

            for (var i = 0; i < reading.Words.Count; i++)
            {
                if (!reading._used[i] && UnsupportedQualifiers.Contains(reading.Words[i]))
                {
                    return null;
                }
            }

            return reading;
        }

        /// <summary>Every word except the ones that only say how to count: "since", "compare", "by month".</summary>
        public string RoutingText() =>
            string.Join(' ', Words.Where((word, index) =>
                !_used[index] || MonthOf(word) > 0 || YearOf(word) is not null || (word == GroupWord && word is not ("month" or "year"))));

        /// <summary>What is left to narrow the rows by, once everything understood is taken out.</summary>
        public List<string> Terms() =>
        [
            .. Words
                .Where((word, index) => !_used[index])
                .Where(word => !Scaffolding.Contains(word) && !IsRequestWord(word) && word is not ("most" or "least"))
                .Where(word => word.Length < 3 || !TextTokenizer.IsStopWord(word))
                .Distinct(StringComparer.Ordinal),
        ];

        private void ReadRelativeDates(DateOnly today)
        {
            for (var i = 0; i + 1 < Words.Count; i++)
            {
                var back = Words[i] is "last" or "previous" ? 1 : Words[i] == "this" ? 0 : -1;

                if (back < 0 || Words[i + 1] is not ("month" or "year") || HasDate)
                {
                    continue;
                }

                if (Words[i + 1] == "month")
                {
                    var month = today.AddMonths(-back);
                    (Month, Year) = (month.Month, month.Year);
                }
                else
                {
                    Year = today.Year - back;
                }

                Use(i, i + 1);
            }
        }

        private bool HasDate => (Month ?? Year) is not null;

        /// <summary>"Compare March and April", "2025 vs 2026". False when it compares something else.</summary>
        private bool ReadComparison()
        {
            if (!Words.Any(CompareWords.Contains))
            {
                return true;
            }

            var months = Indexes(word => MonthOf(word) > 0);
            var years = Indexes(word => YearOf(word) is not null);

            // "This year" alongside two months says which year both are in.
            var saidYear = Month is null ? Year : null;

            if (Month is not null
                || !((months.Count == 2 && years.Count + (saidYear is null ? 0 : 1) <= 1) || (months.Count == 0 && years.Count == 2 && saidYear is null)))
            {
                return false;
            }

            Compare = months.Count == 2
                ? [.. months.Select(i => new Period(MonthOf(Words[i]), years.Count == 1 ? YearOf(Words[years[0]]) : saidYear))]
                : [.. years.Select(i => new Period(null, YearOf(Words[i])))];
            Year = null;

            if (Compare[0] == Compare[1])
            {
                return false;
            }

            Use([.. months, .. years]);
            Use(Indexes(word => CompareWords.Contains(word) || word is "between" or "to" or "than" or "from"));
            return true;
        }

        /// <summary>"Between March and May", "from March to May", "since March".</summary>
        private bool ReadRange()
        {
            for (var i = 0; i < Words.Count; i++)
            {
                if (_used[i])
                {
                    continue;
                }

                if (Words[i] is "between" or "from" && i + 3 < Words.Count
                    && MonthOf(Words[i + 1]) is > 0 and var from
                    && Words[i + 2] == (Words[i] == "between" ? "and" : "to")
                    && MonthOf(Words[i + 3]) is > 0 and var to)
                {
                    if (Range is not null || Month is not null || Compare.Count > 0 || from == to)
                    {
                        return false;
                    }

                    Range = new MonthRange(from, to, Open: false);
                    Use(i, i + 1, i + 2, i + 3);
                }
                else if (Words[i] is "since" or "from" && i + 1 < Words.Count && MonthOf(Words[i + 1]) is > 0 and var start)
                {
                    if (Range is not null || Month is not null || Compare.Count > 0)
                    {
                        return false;
                    }

                    Range = new MonthRange(start, 12, Open: true);
                    Use(i, i + 1);
                }
            }

            if (Range is null)
            {
                return true;
            }

            // A year alongside applies to the whole run of months.
            if (Year is null && Indexes(word => YearOf(word) is not null) is [var year])
            {
                Year = YearOf(Words[year]);
                Use(year);
            }

            return true;
        }

        /// <summary>"By category", "per month", "for each merchant", and "which merchant".</summary>
        private void ReadGrouping()
        {
            for (var i = 0; i + 1 < Words.Count; i++)
            {
                if (_used[i] || _used[i + 1])
                {
                    continue;
                }

                if (GroupWord is null && Words[i] is "by" or "per" or "each"
                    && (Words[i + 1] is "month" or "year" || !Scaffolding.Contains(Words[i + 1])))
                {
                    GroupWord = Words[i + 1];
                    Use(i, i + 1);
                }
                else if (WhichNoun is null && Words[i] == "which"
                    && (Words[i + 1] is "month" or "year" || !(Scaffolding.Contains(Words[i + 1]) || TextTokenizer.IsStopWord(Words[i + 1]))))
                {
                    WhichNoun = Words[i + 1];
                }
            }
        }

        private void ReadSingleDate()
        {
            if (HasDate || Range is not null || Compare.Count > 0)
            {
                return;
            }

            for (var i = 0; i < Words.Count; i++)
            {
                // "may" is far more often a verb, so it counts as a month only where a month would sit.
                if (_used[i] || MonthOf(Words[i]) is not (> 0 and var month)
                    || (Words[i] == "may" && Words.Count > 1 && (i == 0 || Words[i - 1] is not ("in" or "for" or "of"))))
                {
                    continue;
                }

                Month = month;
                Use(i);
                break;
            }

            if (Indexes(word => YearOf(word) is not null) is [var year, ..])
            {
                Year = YearOf(Words[year]);
                Use(year);
            }
        }

        private List<int> Indexes(Func<string, bool> matches) =>
            [.. Enumerable.Range(0, Words.Count).Where(i => !_used[i] && matches(Words[i]))];

        private void Use(params IEnumerable<int> indexes)
        {
            foreach (var index in indexes)
            {
                _used[index] = true;
            }
        }
    }
}
