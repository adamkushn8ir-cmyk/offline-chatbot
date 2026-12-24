namespace Chatbot.Domain.Datasets;

/// <summary>
/// File formats the import pipeline understands.
/// Adding a format means adding a member here and an importer - no existing code changes.
/// </summary>
public enum SourceFileType
{
    Csv = 0,
    Json = 1,
    Txt = 2,
    Pdf = 3,
    Docx = 4,
    Xlsx = 5,
    Markdown = 6,
}
