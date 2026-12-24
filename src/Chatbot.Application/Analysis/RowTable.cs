using Chatbot.Application.Abstractions.Retrieval;
using Chatbot.Application.Text;

namespace Chatbot.Application.Analysis;

/// <summary>
/// One table - a CSV file or a single worksheet - rebuilt from its stored rows.
/// </summary>
internal sealed class RowTable
{
    /// <summary>Numeric columns that identify rather than measure. Adding up years is never the question.</summary>
    private static readonly HashSet<string> IdentifierLabels = new(StringComparer.Ordinal)
    {
        "year", "number", "code", "phone", "mobile", "postcode", "zip", "reference", "ref", "account", "month",
        "day", "date", "time", "row", "index", "isbn", "sku", "id",
    };

    private readonly string?[][] _cells;
    private readonly HashSet<string>[] _rowTerms;

    private RowTable(IReadOnlyList<string> columns, IReadOnlyList<DatasetRow> rows, string?[][] cells)
    {
        Columns = columns;
        Rows = rows;
        _cells = cells;
        _rowTerms = new HashSet<string>[rows.Count];
    }

    public IReadOnlyList<string> Columns { get; }

    public IReadOnlyList<DatasetRow> Rows { get; }

    public string? Cell(int row, int column) => _cells[row][column];

    /// <summary>
    /// Rebuilds the table, or returns null when any row cannot be read back exactly as it was imported.
    /// </summary>
    public static RowTable? TryBuild(IReadOnlyList<DatasetRow> rows, IReadOnlyList<string> columns)
    {
        // A very long row is stored in several pieces. Its cells can no longer be trusted
        // individually, so the table is left alone rather than partly read.
        if (columns.Count == 0 || rows.Select(row => row.RowNumber).Distinct().Count() != rows.Count)
        {
            return null;
        }

        var cells = new string?[rows.Count][];

        for (var i = 0; i < rows.Count; i++)
        {
            if (ParseRow(rows[i].Content, columns) is not { } parsed)
            {
                return null;
            }

            cells[i] = parsed;
        }

        return new RowTable(columns, rows, cells);
    }

    public HashSet<string> LabelTerms(int column) =>
        TermVariants.SetOf(TextTokenizer.TokenizeLabel(Columns[column]).Concat(TableText.Words(Columns[column])));

    public bool IsIdentifier(int column) =>
        TextTokenizer.TokenizeLabel(Columns[column]).Concat(TableText.Words(Columns[column])).Any(IdentifierLabels.Contains);

    /// <summary>True when nearly every filled cell in the column reads as a number.</summary>
    public bool IsNumeric(int column)
    {
        var filled = 0;
        var numeric = 0;

        foreach (var row in _cells)
        {
            if (string.IsNullOrWhiteSpace(row[column]))
            {
                continue;
            }

            filled++;

            if (TableText.TryParseNumber(row[column]!, out _, out _))
            {
                numeric++;
            }
        }

        return filled > 0 && numeric >= filled * 0.9;
    }

    public DateOnly?[]? Dates(int column) => TableText.TryParseDates([.. _cells.Select(row => row[column])]);

    /// <summary>The table's one column of dates, or null when it has none or more than one.</summary>
    public DateOnly?[]? OnlyDates()
    {
        var columns = Enumerable.Range(0, Columns.Count).Select(Dates).Where(dates => dates is not null).ToList();
        return columns is [var only] ? only : null;
    }

    /// <summary>Whether any value in the row contains one of the given word forms.</summary>
    public bool RowContains(int row, IReadOnlyCollection<string> forms)
    {
        var terms = _rowTerms[row] ??= TermVariants.SetOf(_cells[row].SelectMany(TableText.Words));
        return forms.Any(terms.Contains);
    }

    /// <summary>
    /// True for a summary line inside the data. Including one would count everything above it twice.
    /// </summary>
    public bool IsSummaryRow(int row) =>
        _cells[row].Any(cell => cell?.Trim().TrimEnd(':').ToLowerInvariant()
            is "total" or "totals" or "subtotal" or "sub-total" or "sub total" or "grand total" or "sum");

    private static string?[]? ParseRow(string content, IReadOnlyList<string> columns)
    {
        var cells = new string?[columns.Count];
        var position = 0;
        var nextColumn = 0;

        while (position < content.Length)
        {
            var column = ColumnAt(content, position, columns, nextColumn);

            if (column < 0)
            {
                return null;
            }

            var valueStart = position + columns[column].Length + 1;
            var valueEnd = content.Length;
            var following = content.Length;

            for (var i = valueStart; i < content.Length; i++)
            {
                var separator = content[i] == '\n' ? 1 : content[i] == ';' && i + 1 < content.Length && content[i + 1] == ' ' ? 2 : 0;

                // A separator inside a value is only a separator if a later column's name follows it.
                if (separator > 0 && ColumnAt(content, i + separator, columns, column + 1) >= 0)
                {
                    valueEnd = i;
                    following = i + separator;
                    break;
                }
            }

            cells[column] = content[Math.Min(valueStart, valueEnd)..valueEnd].Trim();
            position = following;
            nextColumn = column + 1;
        }

        return cells;
    }

    private static int ColumnAt(string content, int position, IReadOnlyList<string> columns, int from)
    {
        var best = -1;

        for (var c = from; c < columns.Count; c++)
        {
            var name = columns[c];

            if (position + name.Length < content.Length
                && content[position + name.Length] == ':'
                && string.CompareOrdinal(content, position, name, 0, name.Length) == 0
                && (best < 0 || name.Length > columns[best].Length))
            {
                best = c;
            }
        }

        return best;
    }
}
