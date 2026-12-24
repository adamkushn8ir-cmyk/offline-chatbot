using System.Text;
using Chatbot.Application.Abstractions.Ai;
using Chatbot.Application.Routing;
using Chatbot.Application.Text;

namespace Chatbot.Infrastructure.Ai.Providers;

/// <summary>
/// The provider of last resort: always available, no model, no network.
/// </summary>
/// <remarks>
/// <para>
/// It does not generate prose. It ranks the retrieved passages against the question and returns
/// the best of them verbatim, labelled as excerpts. That is a genuinely useful offline answer
/// for "what does my data say about X", and it is honest - the user is reading their own data,
/// not a paraphrase that might have drifted.
/// </para>
/// <para>
/// It exists so that offline mode is never a dead end. With no local model configured and no
/// internet, the application still answers dataset questions instead of showing an error
///. When it cannot help - a general-knowledge
/// question with nothing retrieved - it says exactly that rather than inventing an answer
///.
/// </para>
/// </remarks>
internal sealed class ExtractiveOfflineChatProvider : IOfflineChatProvider
{
    /// <summary>Passages included in an answer. Enough to be useful, few enough to stay readable.</summary>
    private const int MaxPassages = 3;

    /// <summary>A related word is a reason to show a passage, but a weaker one than the word itself.</summary>
    private const double RelatedWordWeight = 0.6;

    private const string NoLocalModelNotice =
        "I'm offline right now, and no local AI model is configured, so I can't compose an answer " +
        "or look anything up online.";

    public string Name => "local/extractive-v1";

    /// <summary>Always true: this is the guaranteed floor beneath every other provider.</summary>
    public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);

    public Task<ChatResponse> GenerateResponseAsync(ChatRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(request.GroundingContext))
        {
            return Task.FromResult(new ChatResponse(
                $"{NoLocalModelNotice}\n\n" +
                "I can still search your imported data. Select a dataset and ask about what it contains, " +
                "and I'll show you the passages that match.",
                Name));
        }

        var passages = RankPassages(request.GroundingContext, request.UserMessage);
        if (passages.Count == 0)
        {
            return Task.FromResult(new ChatResponse(
                $"{NoLocalModelNotice}\n\n" +
                "I searched your selected data and found nothing that matches this question.",
                Name)
            {
                IsStrictlyGrounded = true,
            });
        }

        var builder = new StringBuilder();
        builder.Append("I'm offline, so rather than composing an answer I've pulled the ")
            .Append(passages.Count == 1 ? "passage" : "most relevant passages")
            .AppendLine(" from your data:")
            .AppendLine();

        foreach (var passage in passages)
        {
            builder.AppendLine(passage).AppendLine();
        }

        builder.Append("These are exact excerpts from your imported data. The sources are listed below.");

        return Task.FromResult(new ChatResponse(builder.ToString().TrimEnd(), Name)
        {
            // The reply contains nothing but the user's own data, so the orchestrator can
            // honestly label the answer as coming from imported data alone.
            IsStrictlyGrounded = true,
        });
    }

    /// <summary>
    /// Ranks the context blocks by how many distinct question terms each contains, weighting
    /// rarer terms higher. Deliberately simple: precision comes from the retrieval stage, which
    /// already narrowed this to the top few chunks - this only decides presentation order.
    /// </summary>
    private static List<string> RankPassages(string context, string question)
    {
        var queryTerms = TextTokenizer.DistinctTerms(question);
        if (queryTerms.Count == 0)
        {
            return [];
        }

        var blocks = context
            .Split("[source ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(CleanBlock)
            .Where(block => !string.IsNullOrWhiteSpace(block))
            .ToList();

        if (blocks.Count == 0)
        {
            return [];
        }

        // Terms appearing in most passages don't discriminate between them.
        var documentFrequency = new Dictionary<string, int>(StringComparer.Ordinal);
        var blockTerms = new List<HashSet<string>>(blocks.Count);

        foreach (var block in blocks)
        {
            var terms = TermVariants.SetOf(TextTokenizer.Tokenize(block));
            blockTerms.Add(terms);

            foreach (var term in terms)
            {
                documentFrequency[term] = documentFrequency.GetValueOrDefault(term) + 1;
            }
        }

        var scored = new List<(string Block, double Score, int Index)>(blocks.Count);
        for (var i = 0; i < blocks.Count; i++)
        {
            var score = 0d;
            foreach (var term in queryTerms)
            {
                var literal = TermVariants.Of(term).FirstOrDefault(blockTerms[i].Contains);
                var matched = literal ?? QueryExpansionLexicon.Expand(term).FirstOrDefault(blockTerms[i].Contains);

                if (matched is null)
                {
                    continue;
                }

                var frequency = documentFrequency.GetValueOrDefault(matched, 1);
                var weight = literal is null ? RelatedWordWeight : 1d;
                score += weight * Math.Log(1d + (blocks.Count / (double)frequency));
            }

            if (score > 0)
            {
                scored.Add((blocks[i], score, i));
            }
        }

        // No lexical overlap does not mean no relevance: retrieval already judged these chunks
        // worth including, so fall back to its ordering rather than returning nothing.
        if (scored.Count == 0)
        {
            return [.. blocks.Take(MaxPassages)];
        }

        return
        [
            .. scored
                .OrderByDescending(entry => entry.Score)
                .ThenBy(entry => entry.Index)
                .Take(MaxPassages)
                .Select(entry => entry.Block),
        ];
    }

    /// <summary>Strips the machine-readable source header, leaving the passage the user should read.</summary>
    private static string CleanBlock(string block)
    {
        var headerEnd = block.IndexOf(']', StringComparison.Ordinal);
        var body = headerEnd >= 0 ? block[(headerEnd + 1)..] : block;
        return body.Trim();
    }
}
