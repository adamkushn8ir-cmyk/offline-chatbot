using Chatbot.Application.Text;

namespace Chatbot.Application.Routing;

/// <summary>
/// A small, fixed set of everyday word associations, used to recognise that a question about
/// "energy costs" is a question about a file that says "electricity" and "Utilities".
/// </summary>
/// <remarks>
/// <para>
/// This exists because of a constraint that does not move: routing has to work with no network,
/// and the local embedder is lexical rather than semantic. A semantic model would place "energy"
/// near "electricity" for free; a hashing embedder places them nowhere near each other. Something
/// has to bridge that gap locally, and the choice is between a curated word list and pretending
/// the gap is not there. A user whose file says "electricity bill" and who asks about their
/// energy costs is not asking an unreasonable question.
/// </para>
/// <para>
/// The groups below are ordinary vocabulary for the things people keep files about - money, home,
/// travel, health, reading, time. They are not derived from any particular user's data and are not
/// meant to be exhaustive; a word this list has never heard of simply gets no expansion, which
/// leaves routing exactly as good as it would have been without the list. That is the property
/// that makes a hand-written lexicon acceptable here: it can help, and it cannot silently break a
/// case it does not cover.
/// </para>
/// <para>
/// What it must not become is a synonym dictionary. Every entry widens what a question is taken to
/// mean, and a word related to half the groups would route every question everywhere. Terms that
/// mean genuinely different things in different files - "return", "balance", "charge" - are left
/// out for that reason, even though a thesaurus would list them.
/// </para>
/// <para>
/// Entries are indexed by every form <see cref="TermVariants"/> produces for them, so plurals and
/// simple inflections of anything here are covered without being listed. Both members of an
/// irregular pair do need listing: no suffix rule turns "wrote" into "write".
/// </para>
/// </remarks>
public static class QueryExpansionLexicon
{
    /// <summary>
    /// Words that would send a question to too many places at once are excluded, however related
    /// they might be in the abstract.
    /// </summary>
    private static readonly string[][] Groups =
    [
        // Money leaving the account. The single most common thing a personal dataset records, and
        // the one with the widest everyday vocabulary.
        ["cost", "costs", "price", "spend", "spending", "spent", "expense", "expenses", "expenditure",
         "outgoing", "outgoings", "payment", "paid", "pay", "purchase", "bill", "billed", "amount",
         "budget"],

        // Who the money went to. A file calls this whatever its bank or its owner did.
        ["payee", "merchant", "vendor", "supplier", "retailer", "seller", "recipient", "counterparty"],

        // Utilities. The corpus case that motivated this list, and a real one: almost nobody calls
        // their electricity bill an electricity bill when asking about it.
        ["energy", "electricity", "electric", "power", "utility", "utilities", "gas", "heating",
         "fuel", "water"],

        // Renting and the documents that come with it.
        ["rent", "rental", "lease", "tenancy", "tenant", "landlord", "flat", "apartment", "house",
         "home", "property", "deposit", "accommodation"],

        // Ending an agreement, in the words people actually use for it.
        ["notice", "terminate", "termination", "end", "ending", "cancel", "quit", "leave", "vacate",
         "expire", "expiry"],

        // Reading. "book" is worth carrying because a reading list very often never uses the word.
        ["book", "books", "reading", "read", "title", "author", "wrote", "write", "written", "novel",
         "literature", "publication", "published"],

        // Judgements and superlatives, which is how people ask about a rating column.
        ["rating", "rate", "rated", "score", "star", "stars", "review", "best", "favourite",
         "favorite", "top", "highest", "worst", "lowest"],

        // Exercise. Irregular pairs matter here: "ran" is not reachable from "run" by any rule.
        ["workout", "workouts", "training", "train", "exercise", "run", "ran", "running", "jog",
         "swim", "swimming", "swam", "cycle", "cycling", "ride", "walk", "walking", "activity",
         "fitness"],

        // Extent, which is how a question reaches a numeric column that is never named in words.
        ["distance", "far", "length", "kilometre", "kilometer", "mile", "miles", "pace", "duration",
         "long", "longest"],

        // Food and the weekly shop.
        ["grocery", "groceries", "food", "supermarket", "shop", "shopping"],

        // Getting about.
        ["transport", "transportation", "travel", "commute", "fare", "journey", "ticket", "trip",
         "train", "rail", "bus", "subway", "taxi"],

        // Eating out, which people separate from groceries and ask about separately.
        ["dining", "restaurant", "cafe", "meal", "lunch", "dinner", "breakfast", "takeaway"],

        // Money arriving. Kept apart from the spending group on purpose: conflating the two would
        // make every money question match every money file.
        ["income", "salary", "wage", "wages", "earnings", "earned", "revenue", "dividend",
         "dividends", "interest"],

        // Repairs and upkeep.
        ["repair", "repairs", "maintenance", "fix", "broken", "damage", "damaged", "fault"],

        // Subscriptions, which sit awkwardly between a bill and a purchase.
        ["subscription", "subscriptions", "membership", "plan", "recurring", "monthly"],
    ];

    private static readonly Dictionary<string, string[]> ExpansionsByVariant = BuildIndex();

    /// <summary>
    /// Returns the terms associated with <paramref name="term"/>, already expanded into every form
    /// they might be written as. An unknown term yields none, which leaves routing exactly as it
    /// would have been without this list.
    /// </summary>
    public static IReadOnlyList<string> Expand(string term)
    {
        foreach (var variant in TermVariants.Of(term))
        {
            if (ExpansionsByVariant.TryGetValue(variant, out var expansions))
            {
                return expansions;
            }
        }

        return [];
    }

    /// <summary>
    /// Expands every group once at startup and inverts it, so expansion at query time is a
    /// dictionary lookup rather than a scan of the table.
    /// </summary>
    private static Dictionary<string, string[]> BuildIndex()
    {
        var index = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        foreach (var group in Groups)
        {
            var associations = TermVariants.SetOf(group);

            foreach (var member in group)
            {
                foreach (var key in TermVariants.Of(member))
                {
                    if (!index.TryGetValue(key, out var members))
                    {
                        members = new HashSet<string>(StringComparer.Ordinal);
                        index[key] = members;
                    }

                    // A word may sit in more than one group - "train" is both exercise and travel -
                    // and then it expands to the union, which is the honest reading of an ambiguous
                    // word. Only the word itself is shared, never the groups it joins: "fare" keys
                    // travel and "far" keys distance, and neither leaks into the other.
                    members.UnionWith(associations);
                }
            }
        }

        return index.ToDictionary(
            entry => entry.Key,
            entry => entry.Value.OrderBy(member => member, StringComparer.Ordinal).ToArray(),
            StringComparer.Ordinal);
    }
}
