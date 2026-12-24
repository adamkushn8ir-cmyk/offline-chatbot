using System.Globalization;
using System.Text;

namespace Chatbot.Application.Text;

/// <summary>
/// The one place text is split into terms.
/// </summary>
/// <remarks>
/// <para>
/// Routing, profile building and passage ranking all have to agree on what a "term" is. If they
/// disagree, a question can match a dataset's profile and then fail to match the passage the
/// profile was built from, which is maddening to debug and invisible in any single unit test.
/// So there is exactly one tokeniser.
/// </para>
/// <para>
/// Deliberately not a stemmer. PostgreSQL's <c>english</c> text-search configuration already stems
/// on the lexical side of retrieval; adding a second, differently-behaved stemmer here would make
/// the two halves of hybrid search disagree about what matched.
/// </para>
/// </remarks>
public static class TextTokenizer
{
    /// <summary>
    /// Tokens shorter than this are almost all function words and match everything, so they carry
    /// no signal about which dataset a question is about.
    /// </summary>
    private const int MinimumTokenLength = 3;

    /// <summary>
    /// Common English words that would otherwise dominate every dataset profile and every query.
    /// </summary>
    /// <remarks>
    /// Short by design. A long stop list starts removing words that genuinely discriminate - "how
    /// much" is a stop phrase in a search engine and a strong aggregate signal here. These are only
    /// the words that appear in nearly every sentence regardless of subject.
    /// </remarks>
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "the", "and", "for", "are", "but", "not", "you", "all", "any", "can", "had", "her", "was",
        "one", "our", "out", "day", "get", "has", "him", "his", "how", "man", "new", "now", "old",
        "see", "two", "way", "who", "boy", "did", "its", "let", "put", "say", "she", "too", "use",
        "that", "with", "have", "this", "will", "your", "from", "they", "know", "want", "been",
        "good", "much", "some", "time", "very", "when", "come", "here", "just", "like", "long",
        "make", "many", "over", "such", "take", "than", "them", "well", "were", "what", "about",
        "there", "their", "would", "these", "which", "could", "should", "please", "tell",
    };

    /// <summary>
    /// Splits text into lower-cased terms of letters and digits, dropping short and common words.
    /// </summary>
    /// <param name="text">Any text. Null or empty yields no terms.</param>
    /// <param name="keepStopWords">
    /// True to keep common words. Used where the caller needs the literal words a person typed
    /// rather than the words worth searching on.
    /// </param>
    public static List<string> Tokenize(string? text, bool keepStopWords = false)
    {
        var tokens = new List<string>();

        if (string.IsNullOrEmpty(text))
        {
            return tokens;
        }

        var start = -1;

        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsLetterOrDigit(text[i]))
            {
                if (start < 0)
                {
                    start = i;
                }

                continue;
            }

            if (start >= 0)
            {
                Add(tokens, text.AsSpan(start, i - start), keepStopWords);
                start = -1;
            }
        }

        if (start >= 0)
        {
            Add(tokens, text.AsSpan(start), keepStopWords);
        }

        return tokens;
    }

    /// <summary>Distinct terms, preserving first-seen order so output stays stable across runs.</summary>
    public static List<string> DistinctTerms(string? text, bool keepStopWords = false)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var distinct = new List<string>();

        foreach (var token in Tokenize(text, keepStopWords))
        {
            if (seen.Add(token))
            {
                distinct.Add(token);
            }
        }

        return distinct;
    }

    /// <summary>
    /// Splits a structural label - a column name or a heading - into terms, breaking it at case
    /// boundaries as well as at punctuation.
    /// </summary>
    /// <remarks>
    /// Column names are written the way code is, not the way sentences are: <c>DistanceKm</c>,
    /// <c>total_amount</c>, <c>InvoiceDate</c>. Left whole, a header like <c>DistanceKm</c> is one
    /// term that no question will ever contain, and the single strongest routing signal a tabular
    /// file has is wasted. Split, it contributes "distance", which is the word a person actually
    /// types.
    /// </remarks>
    public static List<string> TokenizeLabel(string? label)
    {
        if (string.IsNullOrEmpty(label))
        {
            return [];
        }

        var spaced = new StringBuilder(label.Length + 8);

        for (var i = 0; i < label.Length; i++)
        {
            var current = label[i];

            // A capital that follows a lower-case letter or digit starts a new word ("DistanceKm"),
            // as does the last capital of a run when a lower-case letter follows it ("PDFReader").
            if (i > 0 && char.IsUpper(current))
            {
                var previous = label[i - 1];
                var startsWord = char.IsLower(previous)
                    || char.IsDigit(previous)
                    || (char.IsUpper(previous) && i + 1 < label.Length && char.IsLower(label[i + 1]));

                if (startsWord)
                {
                    spaced.Append(' ');
                }
            }

            spaced.Append(current);
        }

        return Tokenize(spaced.ToString());
    }

    /// <summary>True when the term would be discarded as too short or too common.</summary>
    public static bool IsStopWord(string term) =>
        term.Length < MinimumTokenLength || StopWords.Contains(term);

    private static void Add(List<string> tokens, ReadOnlySpan<char> token, bool keepStopWords)
    {
        if (token.Length < MinimumTokenLength)
        {
            return;
        }

        var normalised = token.ToString().ToLower(CultureInfo.InvariantCulture);

        if (!keepStopWords && StopWords.Contains(normalised))
        {
            return;
        }

        tokens.Add(normalised);
    }
}
