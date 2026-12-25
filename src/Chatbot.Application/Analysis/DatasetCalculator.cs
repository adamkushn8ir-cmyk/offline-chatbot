using System.Globalization;
using System.Text;
using Chatbot.Application.Abstractions.Persistence;
using Chatbot.Application.Abstractions.Retrieval;
using Chatbot.Application.Common;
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
public sealed partial class DatasetCalculator : IDatasetCalculator
{
    /// <summary>Rows read for one question. Beyond this a calculation belongs in the database, not in memory.</summary>
    private const int MaximumRows = 50_000;

    private const int MaximumCitations = 20;

    private const int MaximumListedRows = MaximumCitations;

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

    /// <summary>Columns that sort rows into kinds, and so are what "the most on" is asking about.</summary>
    private static readonly HashSet<string> CategoryLabels = new(StringComparer.Ordinal)
    {
        "category", "type", "kind", "group", "class", "tag", "activity", "department", "genre",
    };

    /// <summary>Groups listed one by one. The rest are added together on a last line.</summary>
    private const int MaximumGroups = 12;

    private const int MaximumPeriods = 36;

    private readonly IDatasetRepository _datasets;
    private readonly IDatasetRowReader _rows;
    private readonly IClock _clock;
    private readonly ImportOptions _importOptions;
    private readonly ILogger<DatasetCalculator> _logger;

    public DatasetCalculator(
        IDatasetRepository datasets,
        IDatasetRowReader rows,
        IClock clock,
        IOptions<ImportOptions> importOptions,
        ILogger<DatasetCalculator> logger)
    {
        ArgumentNullException.ThrowIfNull(importOptions);

        _datasets = datasets;
        _rows = rows;
        _clock = clock;
        _importOptions = importOptions.Value;
        _logger = logger;
    }

    public async Task<DatasetCalculation?> TryCalculateAsync(
        string question,
        IReadOnlyList<string> earlierQuestions,
        IReadOnlyCollection<Guid> datasetIds,
        Guid userId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(earlierQuestions);
        ArgumentNullException.ThrowIfNull(datasetIds);

        var today = DateOnly.FromDateTime(_clock.UtcNow.UtcDateTime);

        var request = CalculationRequest.Resolve(earlierQuestions, question, today);
        var pattern = ReadPattern(question);

        if (datasetIds.Count == 0 || (request is null && pattern is null))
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
                // A figure that can be worked out comes first: "what do I spend on subscriptions?" is a
                // total where the file has such a category, and a list of what is paid monthly where it has not.
                var calculation = request is null ? null : Calculate(request, dataset, table);
                calculation ??= pattern is { } kind ? FindPattern(kind, dataset, table) : null;

                if (calculation is null)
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

    private static DatasetCalculation? Calculate(CalculationRequest request, Dataset dataset, RowTable table)
    {
        var numeric = Enumerable.Range(0, table.Columns.Count).Where(table.IsNumeric).ToList();
        var kind = request.Kind;
        int? target;

        if (kind == CalculationKind.Count)
        {
            // "How many kilometres" asks for a column to be added up; "how many runs" asks for rows.
            target = ColumnForCountedNoun(request.CountedNoun, table, numeric);
            kind = target is null ? CalculationKind.Count : CalculationKind.Sum;
        }
        else
        {
            target = ChooseColumn(request, table, numeric);

            if (target is null)
            {
                return null;
            }
        }

        // "How many purchases over 50" counts rows, but the 50 still has to be read from a column.
        var measured = target ?? (request.Threshold is null ? null : ChooseColumn(request, table, numeric));

        if (request.Threshold is not null && measured is null)
        {
            return null;
        }

        Grouping? grouping = null;

        if ((request.GroupWord is not null || request.Ranking != Ranking.None)
            && (grouping = Grouping.TryResolve(request, table, measured)) is null)
        {
            return null;
        }

        var work = new Work(request, kind, dataset, table, measured);

        if (request.Compare.Count == 2)
        {
            return ComparePeriods(work);
        }

        if (work.Measure(period: null) is not { } figures)
        {
            return null;
        }

        return grouping is null ? Single(work, figures) : Grouped(work, figures, grouping);
    }

    /// <summary>One figure, with the rows it came from listed underneath.</summary>
    private static DatasetCalculation Single(Work work, Figures figures)
    {
        var source = $"from {Plural(figures.Rows.Count, "row")}";
        var column = work.ColumnName;
        var evidence = figures.Rows;
        string opening;

        switch (work.Kind)
        {
            case CalculationKind.Count:
                opening = Plural(figures.Rows.Count, "matching row");
                break;

            case CalculationKind.Highest or CalculationKind.Lowest:
                var best = figures.Aggregate(work.Kind);
                evidence = [.. figures.Entries.Where(entry => entry.Value == best).Select(entry => entry.Row)];
                var tie = evidence.Count > 1 ? $", {evidence.Count} tied" : string.Empty;
                opening = $"{Label(work.Kind)} {column}: {figures.Format(best, work.Kind)} {source}{tie}";
                break;

            default:
                opening = $"{Label(work.Kind)} {column}: {figures.Format(figures.Aggregate(work.Kind), work.Kind)} {source}";
                break;
        }

        return Describe(work, figures.Selection, opening, [], evidence, listRows: true) with
        {
            FollowUps = SuggestFollowUps(work, figures, grouping: null),
        };
    }

    /// <summary>One figure for each group of rows: a category, a merchant, a month.</summary>
    private static DatasetCalculation? Grouped(Work work, Figures figures, Grouping grouping)
    {
        if (grouping.Split(figures, work.Table) is not { } groups)
        {
            return null;
        }

        var ranked = groups
            .Select(group => (group.Label, Rows: group.Rows, Value: figures.Only(group.Rows).Aggregate(work.Kind)))
            .ToList();

        if (!grouping.IsDated)
        {
            ranked = work.Request.Ranking == Ranking.Least
                ? [.. ranked.OrderBy(group => group.Value).ThenBy(group => group.Label, StringComparer.OrdinalIgnoreCase)]
                : [.. ranked.OrderByDescending(group => group.Value).ThenBy(group => group.Label, StringComparer.OrdinalIgnoreCase)];
        }
        else if (ranked.Count > MaximumPeriods)
        {
            return null;
        }

        var lines = ranked
            .Take(grouping.IsDated || ranked.Count <= MaximumGroups ? ranked.Count : MaximumGroups - 1)
            .Select(group => GroupLine(group.Label, figures.Format(group.Value, work.Kind), group.Rows.Count))
            .ToList();

        if (lines.Count < ranked.Count)
        {
            var rest = ranked.Skip(lines.Count).SelectMany(group => group.Rows).ToList();
            lines.Add(GroupLine(
                $"Other ({Plural(ranked.Count - lines.Count, "group")})",
                figures.Format(figures.Only(rest).Aggregate(work.Kind), work.Kind),
                rest.Count));
        }

        var overall = figures.Format(figures.Aggregate(work.Kind), work.Kind);
        var source = $"from {Plural(figures.Rows.Count, "row")}";
        var title = work.Kind == CalculationKind.Count
            ? $"Rows by {grouping.Name}"
            : $"{Label(work.Kind)} {work.ColumnName} by {grouping.Name}";
        string opening;

        if (work.Request.Ranking == Ranking.None)
        {
            opening = $"{title}: {overall} {source}";
        }
        else
        {
            // One group is not a ranking: there is nothing for it to have beaten.
            if (ranked.Count < 2)
            {
                return null;
            }

            // Months stay in date order on the page, so the winner is looked for, not read off the top.
            var top = work.Request.Ranking == Ranking.Most ? ranked.Max(group => group.Value) : ranked.Min(group => group.Value);
            var winners = ranked.Where(group => group.Value == top).Select(group => group.Label).ToList();
            var most = work.Request.Ranking == Ranking.Most ? "Highest total" : "Lowest total";

            opening = winners.Count == 1
                ? $"{most} {work.ColumnName} by {grouping.Name}: {winners[0]} ({figures.Format(top, work.Kind)} of {overall}) {source}"
                : $"{most} {work.ColumnName} by {grouping.Name}: {Plural(winners.Count, "group")} tied ({figures.Format(top, work.Kind)} each of {overall}) {source}";
        }

        return Describe(work, figures.Selection, opening, lines, figures.Rows, listRows: false) with
        {
            FollowUps = SuggestFollowUps(work, figures, grouping),
        };
    }

    /// <summary>The same figure for two periods, and the gap between them.</summary>
    private static DatasetCalculation? ComparePeriods(Work work)
    {
        var first = work.Measure(work.Request.Compare[0]);
        var second = work.Measure(work.Request.Compare[1]);

        // A period with no rows may be missing from the file rather than empty, so it is not
        // treated as a nought to compare against.
        if (first is null || second is null || first.Symbol != second.Symbol)
        {
            return null;
        }

        var kind = work.Kind;
        var (before, after) = (first.Aggregate(kind), second.Aggregate(kind));
        var (earlier, later) = (work.Request.Compare[0].Name, work.Request.Compare[1].Name);
        var places = Math.Max(first.PlacesFor(kind), second.PlacesFor(kind));
        var gap = after - before;

        var change = gap == 0
            ? "the same"
            : $"{Format(Math.Abs(gap), places, first.Symbol)} {(gap > 0 ? "higher" : "lower")}"
              + (before > 0 ? $" ({(gap > 0 ? "+" : "-")}{Math.Abs(gap) / before * 100:0.#}%)" : string.Empty);

        var title = kind == CalculationKind.Count ? "Rows" : $"{Label(kind)} {work.ColumnName}";
        var selection = second.Selection;
        selection.Filters.RemoveAll(filter => filter == later);
        selection.Filters.Insert(0, $"{earlier} and {later}");
        selection.Notes.InsertRange(0, first.Selection.Notes.Where(note => !selection.Notes.Contains(note)));

        return Describe(
            work,
            selection,
            $"{title}, {later} against {earlier}: {change}",
            [
                GroupLine(earlier, Format(before, places, first.Symbol), first.Rows.Count),
                GroupLine(later, Format(after, places, first.Symbol), second.Rows.Count),
            ],
            [.. first.Rows.Concat(second.Rows)],
            listRows: false);
    }

    private static string GroupLine(string label, string figure, int rows) => $"- {label}: {figure} ({Plural(rows, "row")})";

    private static string Label(CalculationKind kind) => kind switch
    {
        CalculationKind.Sum => "Total",
        CalculationKind.Average => "Average",
        CalculationKind.Median => "Median",
        CalculationKind.Highest => "Highest",
        CalculationKind.Lowest => "Lowest",
        _ => "Rows",
    };

    /// <summary>
    /// Questions that would certainly be answered if asked next. Each is checked against this
    /// table here, so one is never offered and then refused.
    /// </summary>
    private static List<string> SuggestFollowUps(Work work, Figures figures, Grouping? grouping)
    {
        var suggestions = new List<string>();
        var table = work.Table;

        if (grouping is not { IsDated: true } && work.Request.Month is null && work.Request.Compare.Count == 0
            && Grouping.ByMonth(table) is { } months && months.Split(figures, table) is { Count: > 1 and <= MaximumPeriods })
        {
            suggestions.Add("And by month?");
        }

        if (grouping is null or { IsDated: true })
        {
            var categories = Enumerable.Range(0, table.Columns.Count)
                .Where(column => column != work.Measured && !table.IsNumeric(column))
                .Select(column => (Column: column, Word: table.LabelTerms(column).FirstOrDefault(CategoryLabels.Contains)))
                .Where(candidate => candidate.Word is not null)
                .ToList();

            if (categories is [var only]
                && Grouping.ByColumn(table, only.Word!, work.Measured) is { } byCategory
                && byCategory.Split(figures, table) is { Count: > 1 })
            {
                suggestions.Add($"And by {only.Word}?");
            }
        }

        if (work.Request.Ranking == Ranking.None)
        {
            if (work.Kind == CalculationKind.Sum)
            {
                suggestions.Add("And the average?");
            }
            else if (work.Kind is CalculationKind.Average or CalculationKind.Median)
            {
                suggestions.Add("And the total?");
            }
        }

        return suggestions;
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

    private static int? ChooseColumn(CalculationRequest request, RowTable table, List<int> numeric)
    {
        // What the rows are to be grouped by is not what is to be added up.
        var asked = TermVariants.SetOf(request.Words
            .Where(word => word.Length > 2 && word != request.GroupWord)
            .Where(word => request.Ranking == Ranking.None || word != request.WhichNoun));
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
    private static Selection? SelectRows(CalculationRequest request, Dataset dataset, RowTable table, int? target, Period? period)
    {
        var rows = Enumerable.Range(0, table.Rows.Count).ToList();
        var notes = new List<string>();
        var filters = new List<string>();

        var summaries = rows.RemoveAll(table.IsSummaryRow);

        if (summaries > 0)
        {
            notes.Add($"Left out: {Plural(summaries, "total row")}");
        }

        var nameTerms = TermVariants.SetOf(
            TableText.Words(dataset.Name)
                .Concat(TableText.Words(dataset.Description))
                .Concat(TableText.Words(table.Rows[0].DocumentTitle)));

        var (month, year) = period is null ? (request.Month, request.Year) : (period.Month, period.Year);
        var range = period is null ? request.Range : null;

        if (((month ?? year) is not null || range is not null)
            && !FilterByDate(month, year, range, table, ref rows, filters, notes))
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
                filters.Add($"\"{term}\"");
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
            filters.Add($"{string.Join(" or ", WithoutVariants(related).Select(word => $"\"{word}\""))} (for \"{term}\")");
        }

        return new Selection(rows, filters, notes);
    }

    private static bool FilterByDate(
        int? month,
        int? year,
        MonthRange? range,
        RowTable table,
        ref List<int> rows,
        List<string> filters,
        List<string> notes)
    {
        // No date column, or two of them: "in January" cannot be pinned to one meaning.
        if (table.OnlyDates() is not { } values)
        {
            return false;
        }

        // "Since March" means one March. With several years in the file and none named, which
        // one is a guess.
        if (range is { Open: true } && year is null
            && values.Where(date => date is not null).Select(date => date!.Value.Year).Distinct().Count() > 1)
        {
            return false;
        }

        var undated = rows.Count(row => values[row] is null);

        rows =
        [
            .. rows.Where(row => values[row] is { } date
                && (month is null || date.Month == month)
                && (range is null || range.Contains(date.Month))
                && (year is null || date.Year == year)),
        ];

        var months = range switch
        {
            { Open: true } => $"since {CalculationRequest.MonthName(range.From)}",
            not null => $"{CalculationRequest.MonthName(range.From)} to {CalculationRequest.MonthName(range.To)}",
            _ => month is { } single ? CalculationRequest.MonthName(single) : null,
        };

        filters.Add(string.Join(" ", new[] { months, year?.ToString(CultureInfo.InvariantCulture) }.Where(part => part is not null)));

        if (undated > 0)
        {
            notes.Add($"Left out: {Plural(undated, "row")} with no readable date");
        }

        var years = rows.Select(row => values[row]!.Value.Year).Distinct().Order().ToList();

        if (year is null && years.Count > 1)
        {
            notes.Add($"Covers {string.Join(", ", years.Select(covered => covered.ToString(CultureInfo.InvariantCulture)))}");
        }

        return true;
    }

    private static DatasetCalculation Describe(
        Work work,
        Selection selection,
        string opening,
        List<string> lines,
        List<int> evidence,
        bool listRows)
    {
        var table = work.Table;
        var builder = new StringBuilder();
        builder.AppendLine(opening).AppendLine();

        if (lines.Count > 0)
        {
            builder.AppendJoin(Environment.NewLine, lines).AppendLine().AppendLine();
        }

        builder.Append("Counted: ")
            .Append(selection.Filters.Count == 0 ? "every row" : string.Join(", ", selection.Filters))
            .AppendLine();

        foreach (var note in selection.Notes)
        {
            builder.AppendLine(note);
        }

        if (listRows)
        {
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
                builder.AppendLine($"{Plural(evidence.Count - MaximumListedRows, "more row")} not shown");
            }
        }

        return new DatasetCalculation(
            builder.ToString().TrimEnd(),
            work.Dataset.Name,
            [.. evidence.Take(MaximumCitations).Select(row => Cite(work.Dataset, table.Rows[row]))]);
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

    /// <summary>One word for each meaning, so "utility" is not listed beside "utilities".</summary>
    private static List<string> WithoutVariants(IEnumerable<string> words)
    {
        var kept = new List<string>();

        foreach (var word in words)
        {
            if (!kept.Exists(other => TermVariants.Of(other).Intersect(TermVariants.Of(word), StringComparer.Ordinal).Any()))
            {
                kept.Add(word);
            }
        }

        return kept;
    }

    private static string Plural(int count, string noun) =>
        $"{count.ToString("N0", CultureInfo.InvariantCulture)} {noun}{(count == 1 ? string.Empty : "s")}";

    /// <summary>The rows in play, in words the answer can repeat back.</summary>
    private sealed record Selection(List<int> Rows, List<string> Filters, List<string> Notes);

    /// <summary>One table, one question, and the column the question measures.</summary>
    private sealed record Work(CalculationRequest Request, CalculationKind Kind, Dataset Dataset, RowTable Table, int? Measured)
    {
        public string ColumnName => Measured is { } column ? Table.Columns[column] : "rows";

        /// <summary>
        /// Narrows the table to the rows asked about and reads their values. Null when that cannot
        /// be done with certainty, or leaves nothing.
        /// </summary>
        public Figures? Measure(Period? period)
        {
            if (SelectRows(Request, Dataset, Table, Measured, period) is not { } selection || selection.Rows.Count == 0)
            {
                return null;
            }

            return Measured is { } column
                ? Figures.Read(Table, selection, column, Request.IsSpending, Request.Threshold)
                : new Figures(selection, [.. selection.Rows.Select(row => (row, 1m))], string.Empty, 0);
        }
    }

    /// <summary>The values read from the selected rows, all in one currency.</summary>
    private sealed record Figures(Selection Selection, List<(int Row, decimal Value)> Entries, string Symbol, int Places)
    {
        public List<int> Rows => [.. Entries.Select(entry => entry.Row)];

        public static Figures? Read(RowTable table, Selection selection, int column, bool isSpending, Threshold? threshold)
        {
            var readable = new List<(int Row, decimal Value)>();
            var currencies = new HashSet<string>(StringComparer.Ordinal);
            var unreadable = 0;

            foreach (var row in selection.Rows)
            {
                if (table.Cell(row, column) is { Length: > 0 } cell && TableText.TryParseNumber(cell, out var value, out var currency))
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

            var name = table.Columns[column];

            if (unreadable > 0)
            {
                selection.Notes.Add($"Left out: {Plural(unreadable, "row")} with no readable {name}");
            }

            if (isSpending && readable.Exists(entry => entry.Value < 0))
            {
                // Bank exports write money out as a negative. Counting money in against it would
                // understate what was spent.
                var incoming = readable.RemoveAll(entry => entry.Value >= 0);
                readable = [.. readable.Select(entry => (entry.Row, -entry.Value))];

                if (incoming > 0)
                {
                    selection.Notes.Add($"Left out: {Plural(incoming, "row")} of money coming in");
                }
            }

            var symbol = currencies.Single();

            if (threshold is not null)
            {
                readable.RemoveAll(entry => !threshold.Allows(entry.Value));
                selection.Filters.Add($"{name} {threshold.Words} {DatasetCalculator.Format(threshold.Value, threshold.Value.Scale, symbol)}");
            }

            return readable.Count == 0
                ? null
                : new Figures(selection, readable, symbol, readable.Max(entry => (int)entry.Value.Scale));
        }

        public Figures Only(IReadOnlyCollection<int> rows)
        {
            var wanted = rows.ToHashSet();
            return this with { Entries = [.. Entries.Where(entry => wanted.Contains(entry.Row))] };
        }

        public decimal Aggregate(CalculationKind kind) => kind switch
        {
            CalculationKind.Count => Entries.Count,
            CalculationKind.Sum => Entries.Sum(entry => entry.Value),
            CalculationKind.Average => Entries.Average(entry => entry.Value),
            CalculationKind.Highest => Entries.Max(entry => entry.Value),
            CalculationKind.Lowest => Entries.Min(entry => entry.Value),
            _ => Median(),
        };

        public int PlacesFor(CalculationKind kind) => kind switch
        {
            CalculationKind.Count => 0,
            CalculationKind.Average or CalculationKind.Median => Math.Max(Places, 2),
            _ => Places,
        };

        public string Format(decimal value, CalculationKind kind) =>
            DatasetCalculator.Format(value, PlacesFor(kind), kind == CalculationKind.Count ? string.Empty : Symbol);

        private decimal Median()
        {
            var ordered = Entries.Select(entry => entry.Value).Order().ToList();
            var middle = ordered.Count / 2;
            return ordered.Count % 2 == 1 ? ordered[middle] : (ordered[middle - 1] + ordered[middle]) / 2;
        }
    }

    /// <summary>How rows are sorted into groups: by the text in a column, or by the month or year of their date.</summary>
    private sealed class Grouping
    {
        private readonly int? _column;
        private readonly DateOnly?[]? _dates;
        private readonly bool _byYear;

        private Grouping(string name, int? column, DateOnly?[]? dates, bool byYear)
        {
            Name = name;
            _column = column;
            _dates = dates;
            _byYear = byYear;
        }

        public string Name { get; }

        public bool IsDated => _dates is not null;

        public static Grouping? TryResolve(CalculationRequest request, RowTable table, int? measured)
        {
            if (request.GroupWord is { } word)
            {
                return word switch
                {
                    "month" or "months" => ByMonth(table),
                    "year" or "years" => ByColumn(table, word, measured) ?? ByYear(table),
                    _ => ByColumn(table, word, measured),
                };
            }

            // "Which merchant did I spend the most at?" names its own column. A noun that is not a
            // column is not swapped for one that is.
            if (request.WhichNoun is { } noun)
            {
                return ByColumn(table, noun, measured);
            }

            var categories = Enumerable.Range(0, table.Columns.Count)
                .Where(column => column != measured && !table.IsNumeric(column) && table.LabelTerms(column).Overlaps(CategoryLabels))
                .ToList();

            return categories is [var only] ? new Grouping(table.Columns[only], only, null, false) : null;
        }

        public static Grouping? ByMonth(RowTable table) =>
            table.OnlyDates() is { } dates ? new Grouping("month", null, dates, false) : null;

        public static Grouping? ByColumn(RowTable table, string word, int? measured)
        {
            var forms = TermVariants.Of(word);
            var matches = Enumerable.Range(0, table.Columns.Count)
                .Where(column => column != measured && table.LabelTerms(column).Overlaps(forms))
                .ToList();

            // A column of dates would give a group for every day, which is the rows again.
            return matches is [var only] && table.Dates(only) is null
                ? new Grouping(table.Columns[only], only, null, false)
                : null;
        }

        private static Grouping? ByYear(RowTable table) =>
            table.OnlyDates() is { } dates ? new Grouping("year", null, dates, true) : null;

        /// <summary>The groups, each with its rows. Dated groups come back in date order.</summary>
        public List<(string Label, List<int> Rows)>? Split(Figures figures, RowTable table)
        {
            if (_column is { } column)
            {
                var groups = new Dictionary<string, (string Label, List<int> Rows)>(StringComparer.OrdinalIgnoreCase);

                foreach (var row in figures.Rows)
                {
                    var value = table.Cell(row, column)?.Trim();
                    var label = string.IsNullOrEmpty(value) ? "(blank)" : value;

                    if (!groups.TryGetValue(label, out var group))
                    {
                        groups[label] = group = (label, []);
                    }

                    group.Rows.Add(row);
                }

                return [.. groups.Values];
            }

            var dated = figures.Rows.Where(row => _dates![row] is not null).ToList();
            var severalYears = dated.Select(row => _dates![row]!.Value.Year).Distinct().Count() > 1;

            var periods = dated
                .GroupBy(row => _byYear ? (_dates![row]!.Value.Year, 0) : (_dates![row]!.Value.Year, _dates[row]!.Value.Month))
                .OrderBy(period => period.Key)
                .Select(period => (
                    Label: _byYear
                        ? period.Key.Item1.ToString(CultureInfo.InvariantCulture)
                        : CalculationRequest.MonthName(period.Key.Item2)
                          + (severalYears ? " " + period.Key.Item1.ToString(CultureInfo.InvariantCulture) : string.Empty),
                    Rows: period.ToList()))
                .ToList();

            // Rows with no date still count towards the figure at the top, so they get a line of
            // their own rather than quietly going missing from the breakdown.
            if (dated.Count < figures.Rows.Count)
            {
                periods.Add(("(no date)", [.. figures.Rows.Where(row => _dates![row] is null)]));
            }

            return periods;
        }
    }
}
