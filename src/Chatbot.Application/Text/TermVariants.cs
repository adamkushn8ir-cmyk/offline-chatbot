namespace Chatbot.Application.Text;

/// <summary>
/// Produces the small set of forms a term might also be written as, so that "expenses" and
/// "expense" are recognised as the same word without a stemmer.
/// </summary>
/// <remarks>
/// <para>
/// Routing compares the words in a question against the words in a dataset profile. Without this,
/// "how much do I spend" fails to match a file whose header says "Spending", and a user is told
/// their own data does not mention it - which is both wrong and impossible to explain.
/// </para>
/// <para>
/// A set of variants rather than a single canonical stem, and that distinction is not stylistic.
/// Reducing every word to one form means unrelated words collapse together: "fare" and "far"
/// differ by one silent letter, and folding both to "far" silently merged travel vocabulary into
/// distance vocabulary and routed a question about running to a file of receipts. Expanding
/// instead of reducing keeps every original word intact - two terms match only when they share a
/// form, and a form is only ever added, never taken away.
/// </para>
/// <para>
/// Deliberately weaker than a real stemmer. <see cref="TextTokenizer"/> explains why the search
/// path must not stem: PostgreSQL already does that on its own side, and a second, differently
/// behaved stemmer would make the two halves of hybrid search disagree. Variants are used only for
/// routing, where the comparison is between two of our own word lists and never reaches the index.
/// </para>
/// <para>
/// Irregular forms - "ran" for "run", "wrote" for "write" - are out of reach of any suffix rule
/// and are left to <c>QueryExpansionLexicon</c>, which is the honest place for knowledge that
/// cannot be derived.
/// </para>
/// </remarks>
public static class TermVariants
{
    /// <summary>
    /// Shortest stem a suffix rule may leave behind.
    /// </summary>
    /// <remarks>
    /// Below this, stripping stops removing an inflection and starts destroying the word: "bus"
    /// becomes "bu" and "sing" becomes "s".
    /// </remarks>
    private const int MinimumStemLength = 3;

    /// <summary>Ordered longest-first, so "ies" is tried before "es" and "es" before "s".</summary>
    private static readonly string[] Suffixes = ["ies", "ing", "est", "ed", "es", "ly", "s"];

    /// <summary>
    /// Inflections that are added <em>after</em> a silent 'e' is dropped, and so are the only ones
    /// worth putting back.
    /// </summary>
    /// <remarks>
    /// "giving" comes from "give" and "rating" from "rate", so restoring the 'e' is what makes
    /// those pairs meet. A plural 's' never displaces an 'e' - the plural of "care" is "cares", not
    /// "cars" - so leaving it out of this list is what stops "cars" from matching "care".
    /// </remarks>
    private static readonly string[] SuffixesThatDropASilentE = ["ing", "ed", "es"];

    /// <summary>
    /// Returns the forms of an already-lower-cased term, the term itself first. A word no rule
    /// applies to yields only itself.
    /// </summary>
    public static IReadOnlyList<string> Of(string term)
    {
        ArgumentNullException.ThrowIfNull(term);

        var variants = new List<string>(3) { term };

        foreach (var suffix in Suffixes)
        {
            if (!term.EndsWith(suffix, StringComparison.Ordinal))
            {
                continue;
            }

            var stemLength = term.Length - suffix.Length;

            if (stemLength < MinimumStemLength)
            {
                // A shorter suffix might still leave enough behind, so keep looking.
                continue;
            }

            if (suffix == "ies")
            {
                // "categories" and "category" only meet if the plural is turned back into a 'y'.
                Add(variants, string.Concat(term.AsSpan(0, stemLength), "y"));
                break;
            }

            var stem = term[..stemLength];
            Add(variants, stem);

            if (Array.IndexOf(SuffixesThatDropASilentE, suffix) >= 0)
            {
                Add(variants, stem + "e");
            }

            break;
        }

        return variants;
    }

    /// <summary>Every variant of every term, deduplicated. The set a lookup is done against.</summary>
    public static HashSet<string> SetOf(IEnumerable<string> terms)
    {
        ArgumentNullException.ThrowIfNull(terms);

        var set = new HashSet<string>(StringComparer.Ordinal);

        foreach (var term in terms)
        {
            foreach (var variant in Of(term))
            {
                set.Add(variant);
            }
        }

        return set;
    }

    private static void Add(List<string> variants, string variant)
    {
        if (!variants.Contains(variant, StringComparer.Ordinal))
        {
            variants.Add(variant);
        }
    }
}
