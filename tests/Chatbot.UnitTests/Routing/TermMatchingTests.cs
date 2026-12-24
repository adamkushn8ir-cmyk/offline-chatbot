using Chatbot.Application.Routing;
using Chatbot.Application.Text;

namespace Chatbot.UnitTests.Routing;

/// <summary>
/// The word matching underneath routing: which two words count as the same word, and which
/// unrelated words a question may be taken to mean.
/// </summary>
/// <remarks>
/// These sit below <see cref="DatasetRouterTests"/> and exist because a routing failure caused
/// here is nearly invisible from above. A wrongly merged pair of words does not break a score in
/// any obvious way; it quietly makes one dataset answer questions belonging to another, and the
/// corpus test that catches it points at the scoring rather than at the word.
/// </remarks>
public sealed class TermMatchingTests
{
    [Theory]
    [InlineData("giving", "give")]
    [InlineData("expenses", "expense")]
    [InlineData("utilities", "utility")]
    [InlineData("costs", "cost")]
    [InlineData("returned", "return")]
    [InlineData("rating", "rate")]
    [InlineData("highest", "high")]
    public void Variants_RecogniseAWordAndItsInflectionAsTheSameWord(string inflected, string root)
    {
        var shared = TermVariants.Of(inflected).Intersect(TermVariants.Of(root), StringComparer.Ordinal);

        Assert.NotEmpty(shared);
    }

    [Theory]
    // The regression this design exists for. Reducing every word to one stem folded "fare" onto
    // "far", which merged travel vocabulary into distance vocabulary and sent "how far did I run"
    // to a file of receipts.
    [InlineData("fare", "far")]
    // A plural 's' never displaces a silent 'e', so restoring one here would be an invention.
    [InlineData("cars", "care")]
    [InlineData("bill", "bull")]
    public void Variants_KeepUnrelatedWordsApart(string left, string right)
    {
        var shared = TermVariants.Of(left).Intersect(TermVariants.Of(right), StringComparer.Ordinal);

        Assert.Empty(shared);
    }

    [Fact]
    public void Variants_AlwaysOfferTheOriginalWordFirst()
    {
        Assert.Equal("running", TermVariants.Of("running")[0]);
        Assert.Equal(["far"], TermVariants.Of("far"));
    }

    [Fact]
    public void TokenizeLabel_SplitsAColumnNameIntoWordsAQuestionWouldUse()
    {
        // Left whole, "DistanceKm" is a term no question will ever contain, and the strongest
        // routing signal a tabular file has is wasted.
        Assert.Contains("distance", TextTokenizer.TokenizeLabel("DistanceKm"), StringComparer.Ordinal);
        Assert.Contains("duration", TextTokenizer.TokenizeLabel("DurationMinutes"), StringComparer.Ordinal);
        Assert.Contains("amount", TextTokenizer.TokenizeLabel("total_amount"), StringComparer.Ordinal);
        Assert.Contains("reader", TextTokenizer.TokenizeLabel("PDFReader"), StringComparer.Ordinal);
    }

    [Fact]
    public void Expand_RelatesAQuestionsWordsToTheWordsAFileActuallyUses()
    {
        // Nothing in a bank export says "energy".
        Assert.Contains("electricity", QueryExpansionLexicon.Expand("energy"), StringComparer.Ordinal);
        Assert.Contains("expense", QueryExpansionLexicon.Expand("costs"), StringComparer.Ordinal);
        Assert.Contains("author", QueryExpansionLexicon.Expand("wrote"), StringComparer.Ordinal);
    }

    [Fact]
    public void Expand_DoesNotLeakOneSubjectIntoAnother()
    {
        var distance = QueryExpansionLexicon.Expand("far");

        Assert.Contains("distance", distance, StringComparer.Ordinal);

        // "fare" is travel and "far" is extent. They differ by a silent letter, and merging them
        // makes every question about how far someone went a question about their train tickets.
        Assert.DoesNotContain("ticket", distance, StringComparer.Ordinal);
        Assert.Contains("ticket", QueryExpansionLexicon.Expand("fare"), StringComparer.Ordinal);
    }

    [Fact]
    public void Expand_LeavesAWordItHasNeverHeardOfAlone()
    {
        // The property that makes a hand-written lexicon safe: an unknown word gets no expansion,
        // which leaves routing exactly as good as it would have been without the list.
        Assert.Empty(QueryExpansionLexicon.Expand("mortgage"));
        Assert.Empty(QueryExpansionLexicon.Expand("piranesi"));
    }
}
