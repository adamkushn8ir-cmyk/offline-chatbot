using System.Text;
using Chatbot.Application.Abstractions.Import;
using Chatbot.Application.Configuration;
using Microsoft.Extensions.Options;

namespace Chatbot.Application.Chunking;

/// <summary>
/// Splits extracted content into retrieval units.
/// </summary>
/// <remarks>
/// Two strategies, chosen per segment rather than per file:
/// <list type="bullet">
/// <item>
/// A segment that carries a row number is emitted as its own chunk. Merging rows would make
/// "sales.csv - Row 143" a lie, and precise row citations are the point of importing a table.
/// </item>
/// <item>
/// Prose segments are packed up to the target size with an overlap, preferring to break on a
/// paragraph and then a sentence boundary, so a chunk rarely ends mid-thought.
/// </item>
/// </list>
/// Packing never spans a page change, so a chunk's page citation always refers to text that is
/// genuinely on that page.
/// </remarks>
public sealed class TextChunker : IChunker
{
    private static readonly char[] SentenceTerminators = ['.', '!', '?'];

    private readonly RetrievalOptions _options;

    public TextChunker(IOptions<RetrievalOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
    }

    public IReadOnlyList<ChunkDraft> Chunk(ImportedDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var chunks = new List<ChunkDraft>();
        var buffer = new StringBuilder();
        int? bufferPage = null;
        string? bufferSection = null;
        var sequence = 0;

        foreach (var segment in document.Segments)
        {
            var text = segment.Text?.Trim();
            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            if (segment.RowNumber is { } rowNumber)
            {
                // Flush any prose collected before this row so ordering stays faithful.
                FlushBuffer(chunks, buffer, ref sequence, bufferPage, bufferSection);
                bufferPage = null;
                bufferSection = null;

                foreach (var piece in SplitOversized(text))
                {
                    chunks.Add(new ChunkDraft(piece, sequence++, segment.PageNumber, rowNumber, segment.SectionTitle));
                }

                continue;
            }

            // A page or section change starts a new chunk: it keeps citations truthful.
            var boundaryChanged = buffer.Length > 0
                && (segment.PageNumber != bufferPage || !string.Equals(segment.SectionTitle, bufferSection, StringComparison.Ordinal));

            if (boundaryChanged)
            {
                FlushBuffer(chunks, buffer, ref sequence, bufferPage, bufferSection);
            }

            if (buffer.Length == 0)
            {
                bufferPage = segment.PageNumber;
                bufferSection = segment.SectionTitle;
            }
            else
            {
                buffer.Append("\n\n");
            }

            buffer.Append(text);

            while (buffer.Length >= _options.ChunkSizeInCharacters)
            {
                var current = buffer.ToString();
                var breakAt = FindBreakPoint(current, _options.ChunkSizeInCharacters);

                chunks.Add(new ChunkDraft(current[..breakAt].Trim(), sequence++, bufferPage, null, bufferSection));

                // Carry an overlap forward so a fact spanning the boundary is still findable.
                var overlapStart = Math.Max(0, breakAt - _options.ChunkOverlapInCharacters);
                var remainder = current[overlapStart..].TrimStart();

                buffer.Clear();

                // Without this guard a break point at the very end would re-buffer the same
                // text forever; emitting nothing more is the correct outcome there.
                if (remainder.Length == 0 || remainder.Length >= current.Length)
                {
                    break;
                }

                buffer.Append(remainder);
            }
        }

        FlushBuffer(chunks, buffer, ref sequence, bufferPage, bufferSection);
        return chunks;
    }

    private void FlushBuffer(
        List<ChunkDraft> chunks,
        StringBuilder buffer,
        ref int sequence,
        int? page,
        string? section)
    {
        if (buffer.Length == 0)
        {
            return;
        }

        var text = buffer.ToString().Trim();
        buffer.Clear();

        if (text.Length == 0)
        {
            return;
        }

        foreach (var piece in SplitOversized(text))
        {
            chunks.Add(new ChunkDraft(piece, sequence++, page, null, section));
        }
    }

    /// <summary>
    /// Hard-splits text that exceeds the target size and contains no usable break point,
    /// e.g. a single enormous cell value.
    /// </summary>
    private IEnumerable<string> SplitOversized(string text)
    {
        var limit = _options.ChunkSizeInCharacters;
        if (text.Length <= limit)
        {
            yield return text;
            yield break;
        }

        var offset = 0;
        while (offset < text.Length)
        {
            var remaining = text.Length - offset;
            if (remaining <= limit)
            {
                yield return text[offset..].Trim();
                yield break;
            }

            var slice = text.Substring(offset, limit);
            var breakAt = FindBreakPoint(slice, limit);
            yield return slice[..breakAt].Trim();
            offset += breakAt;
        }
    }

    /// <summary>
    /// Chooses where to cut: last paragraph break, else last sentence end, else last space,
    /// else the hard limit. Only breaks past the halfway mark so chunks stay a useful size.
    /// </summary>
    private static int FindBreakPoint(string text, int limit)
    {
        var ceiling = Math.Min(limit, text.Length);
        var floor = ceiling / 2;

        var paragraph = text.LastIndexOf("\n\n", ceiling - 1, ceiling, StringComparison.Ordinal);
        if (paragraph > floor)
        {
            return paragraph;
        }

        var sentence = text.LastIndexOfAny(SentenceTerminators, ceiling - 1, ceiling - floor);
        if (sentence > floor)
        {
            return sentence + 1;
        }

        var space = text.LastIndexOf(' ', ceiling - 1, ceiling - floor);
        return space > floor ? space : ceiling;
    }
}
