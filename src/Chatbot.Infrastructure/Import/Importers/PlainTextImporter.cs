using Chatbot.Application.Abstractions.Import;
using Chatbot.Domain.Datasets;

namespace Chatbot.Infrastructure.Import.Importers;

/// <summary>
/// Imports plain text and Markdown.
/// </summary>
/// <remarks>
/// Splits on blank lines rather than emitting the whole file as one blob, so the chunker sees
/// natural boundaries. Markdown headings become section titles, which surface in citations and
/// give retrieval a second signal beyond the body text.
/// </remarks>
internal sealed class PlainTextImporter : IDataImporter
{
    private static readonly string[] SupportedExtensions = [".txt", ".md", ".markdown"];

    public bool CanHandle(string fileExtension) =>
        Array.Exists(SupportedExtensions, ext => string.Equals(ext, fileExtension, StringComparison.OrdinalIgnoreCase));

    public async Task<ImportedData> ImportAsync(Stream file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);

        // detectEncodingFromByteOrderMarks handles UTF-8/16 BOMs; UTF-8 is the fallback, which
        // is right for the overwhelming majority of text files.
        using var reader = new StreamReader(file, detectEncodingFromByteOrderMarks: true, leaveOpen: true);

        var segments = new List<ImportedSegment>();
        var paragraph = new List<string>();
        string? currentSection = null;

        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            var trimmed = line.Trim();

            if (TryReadHeading(trimmed, out var heading))
            {
                Flush(segments, paragraph, currentSection);
                currentSection = heading;
                continue;
            }

            if (trimmed.Length == 0)
            {
                Flush(segments, paragraph, currentSection);
                continue;
            }

            paragraph.Add(trimmed);
        }

        Flush(segments, paragraph, currentSection);

        if (segments.Count == 0)
        {
            return ImportedData.Empty(DatasetContentKind.Documents);
        }

        return new ImportedData(
            DatasetContentKind.Documents,
            [new ImportedDocument("Document", segments)],
            RecordCount: segments.Count);
    }

    private static void Flush(List<ImportedSegment> segments, List<string> paragraph, string? section)
    {
        if (paragraph.Count == 0)
        {
            return;
        }

        var text = string.Join(' ', paragraph);
        paragraph.Clear();

        if (text.Length > 0)
        {
            segments.Add(new ImportedSegment(text) { SectionTitle = section });
        }
    }

    /// <summary>
    /// Recognises an ATX Markdown heading (<c># Title</c>). In a plain <c>.txt</c> file a line
    /// starting with '#' is almost always a heading or a comment, and treating it as a section
    /// title is harmless either way.
    /// </summary>
    private static bool TryReadHeading(string line, out string heading)
    {
        heading = string.Empty;

        if (line.Length < 2 || line[0] != '#')
        {
            return false;
        }

        var level = 0;
        while (level < line.Length && line[level] == '#')
        {
            level++;
        }

        // More than six hashes is not a heading in any Markdown dialect.
        if (level > 6 || level >= line.Length || line[level] != ' ')
        {
            return false;
        }

        heading = line[(level + 1)..].Trim();
        return heading.Length > 0;
    }
}
