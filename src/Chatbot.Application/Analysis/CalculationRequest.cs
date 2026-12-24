using Chatbot.Application.Text;

namespace Chatbot.Application.Analysis;

internal enum CalculationKind
{
    Sum,
    Average,
    Highest,
    Lowest,
    Count,
}

/// <summary>What sort of quantity the wording implies, when it names no column.</summary>
internal enum Measure
{
    Unspecified,
    Money,
    Distance,
    Duration,
}

/// <summary>
/// The calculation a question asks for, read from its wording.
/// </summary>
/// <remarks>
/// Reading is deliberately strict. Any qualifier this class does not understand - "last month",
/// "except", "more than" - makes the whole question unreadable rather than being ignored, because
/// ignoring it would produce an exact-looking answer to a different question.
/// </remarks>
internal sealed record CalculationRequest(
    CalculationKind Kind,
    Measure Measure,
    bool IsSpending,
    int? Month,
    int? Year,
    IReadOnlyList<string> Terms,
    string? CountedNoun)
{
    private static readonly HashSet<string> UnsupportedQualifiers = new(StringComparer.Ordinal)
    {
        "last", "previous", "next", "recent", "recently", "latest", "earliest", "first", "yesterday", "today",
        "tomorrow", "ago", "week", "weeks", "weekend", "weekly", "daily", "since", "until", "before", "after",
        "between", "during", "except", "excluding", "without", "not", "never", "other", "than", "under", "over",
        "above", "below", "per", "each", "every", "by", "versus", "vs", "compare", "compared", "difference",
        "percent", "percentage", "proportion", "change", "changed", "trend", "increase", "decrease", "or",
        "median", "mode", "rank", "second", "third", "quarter", "why", "predict", "forecast",
    };

    private static readonly HashSet<string> AverageWords = new(StringComparer.Ordinal) { "average", "mean" };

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
    };

    private static readonly string[] MonthNames =
    [
        "january", "february", "march", "april", "may", "june", "july", "august", "september", "october",
        "november", "december",
    ];

    public static CalculationRequest? TryParse(string question)
    {
        var words = TableText.Words(question);

        if (words.Count == 0 || IsSeveralQuestions(question, words) || words.Any(UnsupportedQualifiers.Contains))
        {
            return null;
        }

        if (ReadKind(words) is not { } kind)
        {
            return null;
        }

        var month = ReadMonth(words, out var monthWord);
        var year = ReadYear(words, out var yearWord);

        var terms = words
            .Where(word => word != monthWord && word != yearWord)
            .Where(word => !Scaffolding.Contains(word) && !IsRequestWord(word))
            .Where(word => word.Length < 3 || !TextTokenizer.IsStopWord(word))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return new CalculationRequest(
            kind,
            ReadMeasure(words),
            words.Any(SpendingWords.Contains),
            month,
            year,
            terms,
            kind == CalculationKind.Count ? WordAfter(words, "many") : null);
    }

    public static string MonthName(int month) =>
        char.ToUpperInvariant(MonthNames[month - 1][0]) + MonthNames[month - 1][1..];

    private static bool IsRequestWord(string word) =>
        AverageWords.Contains(word) || HighestWords.Contains(word) || LowestWords.Contains(word)
        || TotalWords.Contains(word) || SpendingWords.Contains(word) || MoneyWords.Contains(word);

    private static CalculationKind? ReadKind(List<string> words)
    {
        var highest = words.Any(HighestWords.Contains) || Follows(words, "most", "expensive");
        var lowest = words.Any(LowestWords.Contains) || Follows(words, "least", "expensive");

        // "What did I spend the most on?" needs rows grouped and compared, which is a different
        // calculation from finding the single highest row. Better unanswered than answered wrongly.
        if ((words.Contains("most") && !Follows(words, "most", "expensive"))
            || (words.Contains("least") && !Follows(words, "least", "expensive"))
            || (highest && lowest))
        {
            return null;
        }

        if (words.Any(AverageWords.Contains))
        {
            return highest || lowest ? null : CalculationKind.Average;
        }

        if (highest)
        {
            return CalculationKind.Highest;
        }

        if (lowest)
        {
            return CalculationKind.Lowest;
        }

        if (Follows(words, "how", "many"))
        {
            return CalculationKind.Count;
        }

        var asksForSum = words.Any(TotalWords.Contains)
            || words.Any(SpendingWords.Contains)
            || Follows(words, "how", "much")
            || Follows(words, "how", "far")
            || Follows(words, "how", "long");

        return asksForSum ? CalculationKind.Sum : null;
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

    private static int? ReadMonth(List<string> words, out string? matched)
    {
        for (var i = 0; i < words.Count; i++)
        {
            var word = words[i];
            var index = Array.FindIndex(MonthNames, name =>
                name == word || (word.Length == 3 && name.StartsWith(word, StringComparison.Ordinal)) || (word == "sept" && name == "september"));

            // "may" is far more often a verb, so it counts as a month only where a month would sit.
            if (index < 0 || (word == "may" && (i == 0 || words[i - 1] is not ("in" or "for" or "of"))))
            {
                continue;
            }

            matched = word;
            return index + 1;
        }

        matched = null;
        return null;
    }

    private static int? ReadYear(List<string> words, out string? matched)
    {
        matched = words.Find(word => word.Length == 4 && int.TryParse(word, out var value) && value is >= 1900 and <= 2100);
        return matched is null ? null : int.Parse(matched, System.Globalization.CultureInfo.InvariantCulture);
    }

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
}
