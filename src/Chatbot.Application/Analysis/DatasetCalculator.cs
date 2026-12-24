using System.Globalization;
using System.Text;
using Chatbot.Application.Abstractions.Persistence;
using Chatbot.Application.Abstractions.Retrieval;
using Chatbot.Application.Configuration;
using Chatbot.Application.Routing;
using Chatbot.Application.Text;
using Chatbot.Domain.Conversations;
using Chatbot.Domain.Datasets;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Chatbot.Application.Analysis;

/// <summary>
/// Works out totals, averages, counts and extremes from the rows of a tabular dataset.
/// </summary>
/// <remarks>
/// <para>
/// The governing rule is that a wrong figure is worse than no figure. Everything that could make
/// one wrong - a word that matches nothing, two columns that could both be meant, mixed currencies,
/// a date order that cannot be settled, a file too large to have been read whole - ends the attempt
/// and leaves the question to ordinary retrieval, which quotes instead of concluding.
/// </para>
/// <para>
/// What does get answered always states which rows were counted and what was left out, so the
/// reader can check it rather than having to trust it.
/// </para>
/// </remarks>
public sealed class DatasetCalculator : IDatasetCalculator
{
    /// <summary>Rows read for one question. Beyond this a calculation belongs in the database, not in memory.</summary>
    private const int MaximumRows = 50_000;

    private const int MaximumCitations = 20;

    private const int MaximumListedRows = 10;

    private static readonly HashSet<string> MoneyLabels = new(StringComparer.Ordinal)
    {
        "amount", "price", "cost", "total", "spend", "spent", "spending", "paid", "payment", "debit", "value",
        "fee", "charge", "salary", "income", "revenue",
    };

    private static readonly HashSet<string> DistanceLabels = new(StringComparer.Ordinal)
    {
        "distance", "km", "kilometre", "kilometer", "mile", "metre", "meter",
    };

    private static readonly HashSet<string> DurationLabels = new(StringComparer.Ordinal)
    {
        "duration", "minute", "minutes", "hour", "hours", "second", "seconds", "mins",
    };

    private readonly IDatasetRepository _datasets;
    private readonly IDatasetRowReader _rows;
    private readonly ImportOptions _importOptions;
    private readonly ILogger<DatasetCalculator> _logger;

    public DatasetCalculator(
        IDatasetRepository datasets,
        IDatasetRowReader rows,
        IOptions<ImportOptions> importOptions,
        ILogger<DatasetCalculator> logger)
    {
        ArgumentNullException.ThrowIfNull(importOptions);

        _datasets = datasets;
        _rows = rows;
        _importOptions = importOptions.Value;
        _logger = logger;
    }

    public async Task<DatasetCalculation?> TryCalculateAsync(
        string question,
        IReadOnlyCollection<Guid> datasetIds,
        Guid userId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(datasetIds);

        if (datasetIds.Count == 0 || CalculationRequest.TryParse(question) is not { } request)
        {
            return null;
        }

        // The same ownership gate retrieval goes through, applied before a single row is read.
        var authorised = await _datasets
            .GetQueryableAsync(datasetIds, userId, cancellationToken)
            .ConfigureAwait(false);

        DatasetCalculation? found = null;

        foreach (var dataset in authorised)
        {
            foreach (var table in await LoadTablesAsync(dataset, cancellationToken).ConfigureAwait(false))
            {
                if (Calculate(request, question, dataset, table) is not { } calculation)
                {
                    continue;
                }

                if (found is not null)
                {
                    _logger.LogInformation("Two tables could each answer the calculation, so neither was used.");
                    return null;
                }

                found = calculation;
            }
        }

        return found;
    }

    private async Task<IReadOnlyList<RowTable>> LoadTablesAsync(Dataset dataset, CancellationToken cancellationToken)
    {
        var columns = dataset.Profile.FieldNames;

        // A full label list may have been cut short, and a file at the import limit certainly was.
        // Either way something is missing, so nothing exact can be said about it.
        if (dataset.ContentKind != DatasetContentKind.Records
            || columns.Count is 0 or >= DatasetProfile.MaxLabels
            || dataset.RecordCount >= _importOptions.MaxRecordsPerFile)
        {
            return [];
        }

        var rows = await _rows.ReadAllAsync(dataset.Id, MaximumRows, cancellationToken).ConfigureAwait(false);

        if (rows is null)
        {
            _logger.LogInformation("Dataset {DatasetId} is too large to calculate over in memory.", dataset.Id);
            return [];
        }

        return
        [
            .. rows.GroupBy(row => row.DocumentId)
                .Select(sheet => RowTable.TryBuild([.. sheet], columns))
                .OfType<RowTable>(),
        ];
    }

    private static DatasetCalculation? Calculate(
        CalculationRequest request,
        string question,
        Dataset dataset,
        RowTable table)
    {
        var numeric = Enumerable.Range(0, table.Columns.Count).Where(table.IsNumeric).ToList();
        var kind = request.Kind;
        int? target = null;

        if (kind == CalculationKind.Count)
        {
            // "How many kilometres" asks for a column to be added up; "how many runs" asks for rows.
            target = ColumnForCountedNoun(request.CountedNoun, table, numeric);
            kind = target is null ? CalculationKind.Count : CalculationKind.Sum;
        }
        else
        {
            target = ChooseColumn(request, question, table, numeric);

            if (target is null)
            {
                return null;
            }
        }

        if (SelectRows(request, dataset, table, target) is not { } selection || selection.Rows.Count == 0)
        {
            return null;
        }

        return kind == CalculationKind.Count
            ? Describe(dataset, table, selection, selection.Rows, [CountSentence(dataset, selection)])
            : Compute(kind, request.IsSpending, dataset, table, selection, target!.Value);
    }

    private static int? ColumnForCountedNoun(string? noun, RowTable table, List<int> numeric)
    {
        if (noun is null)
        {
            return null;
        }

        var forms = TermVariants.Of(noun);
        var labels = DistanceLabels.Overlaps(forms) ? DistanceLabels
            : DurationLabels.Overlaps(forms) ? DurationLabels
            : null;

        // Only a unit can be summed this way. "How many books" next to a "Books" column is still
        // too close to call, so it falls through to counting rows, which says what it counted.
        if (labels is null)
        {
            return null;
        }

        var matches = numeric
            .Where(column => !table.IsIdentifier(column) && table.LabelTerms(column).Overlaps(labels))
            .ToList();

        return matches.Count == 1 ? matches[0] : null;
    }

    private static int? ChooseColumn(CalculationRequest request, string question, RowTable table, List<int> numeric)
    {
        var asked = TermVariants.SetOf(TableText.Words(question).Where(word => word.Length > 2));
        var named = numeric.Where(column => table.LabelTerms(column).Overlaps(asked)).ToList();

        if (named.Count > 0)
        {
            return named.Count == 1 ? named[0] : null;
        }

        var measurable = numeric.Where(column => !table.IsIdentifier(column)).ToList();

        if (request.Measure == Measure.Unspecified)
        {
            return measurable.Count == 1 ? measurable[0] : null;
        }

        var labels = request.Measure switch
        {
            Measure.Money => MoneyLabels,
            Measure.Distance => DistanceLabels,
            _ => DurationLabels,
        };

        var implied = measurable.Where(column => table.LabelTerms(column).Overlaps(labels)).ToList();
        return implied.Count == 1 ? implied[0] : null;
    }

    /// <summary>
    /// Narrows the table to the rows the question is about, or returns null when any part of the
    /// question cannot be accounted for.
    /// </summary>
    private static Selection? SelectRows(CalculationRequest request, Dataset dataset, RowTable table, int? target)
    {
        var rows = Enumerable.Range(0, table.Rows.Count).ToList();
        var notes = new List<string>();
        var filters = new List<string>();

        var summaries = rows.RemoveAll(table.IsSummaryRow);

        if (summaries > 0)
        {
            notes.Add($"{Plural(summaries, "row")} already holding a total {(summaries == 1 ? "was" : "were")} left out, so nothing is counted twice.");
        }

        var nameTerms = TermVariants.SetOf(
            TableText.Words(dataset.Name)
                .Concat(TableText.Words(dataset.Description))
                .Concat(TableText.Words(table.Rows[0].DocumentTitle)));

        if ((request.Month ?? request.Year) is not null
            && !FilterByDate(request, table, ref rows, filters, notes))
        {
            return null;
        }

        var labelTerms = Enumerable.Range(0, table.Columns.Count)
            .SelectMany(table.LabelTerms)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var term in request.Terms)
        {
            var forms = TermVariants.Of(term);

            if ((target is { } column && table.LabelTerms(column).Overlaps(forms)) || nameTerms.Overlaps(forms))
            {
                continue;
            }

            if (Enumerable.Range(0, table.Rows.Count).Any(row => table.RowContains(row, forms)))
            {
                rows = [.. rows.Where(row => table.RowContains(row, forms))];
                filters.Add($"mentioning \"{term}\"");
                continue;
            }

            var associations = QueryExpansionLexicon.Expand(term);

            if (labelTerms.Overlaps(forms) || labelTerms.Overlaps(associations) || nameTerms.Overlaps(associations))
            {
                // Names what the table is about rather than which of its rows are wanted.
                continue;
            }

            var related = associations
                .Where(word => Enumerable.Range(0, table.Rows.Count).Any(row => table.RowContains(row, [word])))
                .ToList();

            if (related.Count == 0)
            {
                return null;
            }

            rows = [.. rows.Where(row => table.RowContains(row, related))];
            filters.Add($"mentioning {string.Join(" or ", related.Select(word => $"\"{word}\""))} (taken to mean \"{term}\")");
        }

        return new Selection(rows, filters, notes);
    }

    private static bool FilterByDate(
        CalculationRequest request,
        RowTable table,
        ref List<int> rows,
        List<string> filters,
        List<string> notes)
    {
        var dateColumns = Enumerable.Range(0, table.Columns.Count)
            .Select(table.Dates)
            .Where(dates => dates is not null)
            .ToList();

        // No date column, or two of them: "in January" cannot be pinned to one meaning.
        if (dateColumns.Count != 1)
        {
            return false;
        }

        var values = dateColumns[0]!;
        var undated = rows.Count(row => values[row] is null);

        rows =
        [
            .. rows.Where(row => values[row] is { } date
                && (request.Month is null || date.Month == request.Month)
                && (request.Year is null || date.Year == request.Year)),
        ];

        var period = string.Join(" ", new[]
        {
            request.Month is { } month ? CalculationRequest.MonthName(month) : null,
            request.Year?.ToString(CultureInfo.InvariantCulture),
        }.Where(part => part is not null));

        filters.Add($"dated {period}");

        if (undated > 0)
        {
            notes.Add($"{Plural(undated, "row")} with no readable date {(undated == 1 ? "was" : "were")} left out.");
        }

        var years = rows.Select(row => values[row]!.Value.Year).Distinct().Order().ToList();

        if (request.Year is null && years.Count > 1)
        {
            notes.Add($"This covers {string.Join(", ", years.Select(year => year.ToString(CultureInfo.InvariantCulture)))}. Add a year to the question to narrow it.");
        }

        return true;
    }

    private static DatasetCalculation? Compute(
        CalculationKind kind,
        bool isSpending,
        Dataset dataset,
        RowTable table,
        Selection selection,
        int target)
    {
        var readable = new List<(int Row, decimal Value)>();
        var currencies = new HashSet<string>(StringComparer.Ordinal);
        var unreadable = 0;

        foreach (var row in selection.Rows)
        {
            if (table.Cell(row, target) is { Length: > 0 } cell && TableText.TryParseNumber(cell, out var value, out var currency))
            {
                readable.Add((row, value));
                currencies.Add(currency);
            }
            else
            {
                unreadable++;
            }
        }

        if (readable.Count == 0 || currencies.Count > 1)
        {
            return null;
        }

        var column = table.Columns[target];

        if (unreadable > 0)
        {
            selection.Notes.Add($"{Plural(unreadable, "row")} with no readable {column} {(unreadable == 1 ? "was" : "were")} left out.");
        }

        if (isSpending && readable.Exists(entry => entry.Value < 0))
        {
            // Bank exports write money out as a negative. Counting money in against it would
            // understate what was spent.
            var incoming = readable.RemoveAll(entry => entry.Value >= 0);
            readable = [.. readable.Select(entry => (entry.Row, -entry.Value))];

            if (incoming > 0)
            {
                selection.Notes.Add($"{Plural(incoming, "row")} of money coming in {(incoming == 1 ? "was" : "were")} left out.");
            }
        }

        var symbol = currencies.Single();
        var places = readable.Max(entry => (int)entry.Value.Scale);
        var source = $"{Plural(readable.Count, "row")} in {dataset.Name}";

        switch (kind)
        {
            case CalculationKind.Sum:
                return Describe(dataset, table, selection, [.. readable.Select(entry => entry.Row)],
                    [$"The total {column} is {Format(readable.Sum(entry => entry.Value), places, symbol)}, from {source}."]);

            case CalculationKind.Average:
                return Describe(dataset, table, selection, [.. readable.Select(entry => entry.Row)],
                    [$"The average {column} is {Format(readable.Average(entry => entry.Value), Math.Max(places, 2), symbol)}, from {source}."]);

            default:
                var best = kind == CalculationKind.Highest
                    ? readable.Max(entry => entry.Value)
                    : readable.Min(entry => entry.Value);
                var winners = readable.Where(entry => entry.Value == best).Select(entry => entry.Row).ToList();
                var superlative = kind == CalculationKind.Highest ? "highest" : "lowest";
                var tie = winners.Count > 1 ? $" {winners.Count} rows share it." : string.Empty;

                return Describe(dataset, table, selection, winners,
                    [$"The {superlative} {column} is {Format(best, places, symbol)}, out of {source}.{tie}"]);
        }
    }

    private static string CountSentence(Dataset dataset, Selection selection) =>
        $"There {(selection.Rows.Count == 1 ? "is" : "are")} {Plural(selection.Rows.Count, "matching row")} in {dataset.Name}.";

    private static DatasetCalculation Describe(
        Dataset dataset,
        RowTable table,
        Selection selection,
        List<int> evidence,
        IEnumerable<string> opening)
    {
        var builder = new StringBuilder();
        builder.AppendJoin(' ', opening).AppendLine().AppendLine();

        builder.Append("Rows counted: ")
            .Append(selection.Filters.Count == 0 ? "every row in the file" : "those " + string.Join(", and ", selection.Filters))
            .AppendLine(".");

        foreach (var note in selection.Notes)
        {
            builder.AppendLine(note);
        }

        builder.AppendLine();

        foreach (var row in evidence.Take(MaximumListedRows))
        {
            builder.Append("- Row ")
                .Append(table.Rows[row].RowNumber.ToString(CultureInfo.InvariantCulture))
                .Append(": ")
                .AppendLine(table.Rows[row].Content.ReplaceLineEndings("; ").TrimEnd(';', ' '));
        }

        if (evidence.Count > MaximumListedRows)
        {
            builder.Append("- and ")
                .Append((evidence.Count - MaximumListedRows).ToString("N0", CultureInfo.InvariantCulture))
                .AppendLine(" more.");
        }

        return new DatasetCalculation(
            builder.ToString().TrimEnd(),
            dataset.Name,
            [.. evidence.Take(MaximumCitations).Select(row => Cite(dataset, table.Rows[row]))]);
    }

    private static MessageCitation Cite(Dataset dataset, DatasetRow row)
    {
        const int maxLength = 220;
        var content = row.Content.ReplaceLineEndings(" ").Trim();

        return new MessageCitation(
            dataset.Id,
            dataset.Name,
            row.DocumentId,
            row.ChunkId,
            row.SourceFile,
            PageNumber: null,
            row.RowNumber,
            row.SectionTitle,
            content.Length <= maxLength ? content : content[..maxLength].TrimEnd() + "...");
    }

    private static string Format(decimal value, int places, string symbol)
    {
        var magnitude = Math.Abs(value).ToString("N" + places.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        return (value < 0 ? "-" : string.Empty) + symbol + magnitude;
    }

    private static string Plural(int count, string noun) =>
        $"{count.ToString("N0", CultureInfo.InvariantCulture)} {noun}{(count == 1 ? string.Empty : "s")}";

    /// <summary>The rows in play, in words the answer can repeat back.</summary>
    private sealed record Selection(List<int> Rows, List<string> Filters, List<string> Notes);
}
