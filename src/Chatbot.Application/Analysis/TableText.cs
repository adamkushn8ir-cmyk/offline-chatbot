using System.Globalization;
using System.Text.RegularExpressions;

namespace Chatbot.Application.Analysis;

/// <summary>Reads words, numbers and dates out of cell text, refusing anything ambiguous.</summary>
internal static partial class TableText
{
    private static readonly string[] UnambiguousDateFormats =
    [
        "yyyy-MM-dd", "yyyy/MM/dd", "yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss",
        "yyyy-MM-ddTHH:mm:ssZ", "d MMM yyyy", "dd MMM yyyy", "d MMMM yyyy", "dd MMMM yyyy", "MMM d, yyyy",
        "MMMM d, yyyy", "dd-MMM-yyyy", "d-MMM-yyyy",
    ];

    /// <summary>
    /// Every word, lower-cased, of any length. Unlike the search tokeniser this drops nothing: a
    /// short word such as "TV" may be the only thing narrowing the question.
    /// </summary>
    public static List<string> Words(string? text)
    {
        var words = new List<string>();

        foreach (Match match in WordPattern().Matches(text ?? string.Empty))
        {
            words.Add(match.Value.ToLowerInvariant());
        }

        return words;
    }

    /// <summary>
    /// Parses a plain or currency amount. Rejects percentages, codes with leading zeros and
    /// decimal-comma notation, where a guess could be wrong by a factor of a thousand.
    /// </summary>
    public static bool TryParseNumber(string text, out decimal value, out string currency)
    {
        value = 0;
        currency = string.Empty;

        var match = NumberPattern().Match(text.Trim());

        if (!match.Success)
        {
            return false;
        }

        var digits = match.Groups["digits"].Value.Replace(",", string.Empty, StringComparison.Ordinal);

        if (!decimal.TryParse(digits, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value))
        {
            return false;
        }

        currency = match.Groups["currency"].Value;

        if (match.Groups["sign"].Success || match.Groups["innersign"].Success || match.Groups["open"].Success)
        {
            value = -value;
        }

        return match.Groups["open"].Success == match.Groups["close"].Success;
    }

    /// <summary>
    /// Parses a whole column of dates at once, because whether 04/01 is January or April can only
    /// be settled by the other values. Returns null when the column is not dates or stays ambiguous.
    /// </summary>
    public static DateOnly?[]? TryParseDates(IReadOnlyList<string?> values)
    {
        var parsed = new DateOnly?[values.Count];
        var slashed = new List<(int Index, int First, int Second, int Year)>();
        var filled = 0;
        var recognised = 0;

        for (var i = 0; i < values.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(values[i]))
            {
                continue;
            }

            filled++;
            var text = values[i]!.Trim();

            if (DateTime.TryParseExact(text, UnambiguousDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var exact))
            {
                parsed[i] = DateOnly.FromDateTime(exact);
                recognised++;
                continue;
            }

            var match = SlashedDatePattern().Match(text);

            if (match.Success)
            {
                slashed.Add((
                    i,
                    int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
                    int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
                    int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture)));
                recognised++;
            }
        }

        if (filled == 0 || recognised < filled * 0.9)
        {
            return null;
        }

        if (slashed.Count == 0)
        {
            return parsed;
        }

        var dayFirst = slashed.Exists(date => date.First > 12);
        var monthFirst = slashed.Exists(date => date.Second > 12);

        if (dayFirst == monthFirst)
        {
            return null;
        }

        foreach (var (index, first, second, year) in slashed)
        {
            var (day, month) = dayFirst ? (first, second) : (second, first);

            if (month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month))
            {
                parsed[index] = new DateOnly(year, month, day);
            }
        }

        return parsed;
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex WordPattern();

    [GeneratedRegex(@"^(?<open>\()?(?<sign>-)?(?<currency>[£$€¥])?\s?(?<innersign>-)?(?<digits>(?:0|[1-9]\d{0,2}(?:,\d{3})+|[1-9]\d*)(?:\.\d+)?)(?<close>\))?$")]
    private static partial Regex NumberPattern();

    [GeneratedRegex(@"^(\d{1,2})[/.-](\d{1,2})[/.-](\d{4})(?:\s.*)?$")]
    private static partial Regex SlashedDatePattern();
}
