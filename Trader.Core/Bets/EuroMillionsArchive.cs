using System.Globalization;
using System.Text.RegularExpressions;

namespace Trader.Core.Bets;

public sealed record ArchiveParseResult(
    IReadOnlyList<EuroMillionsDrawDto> Draws,
    IReadOnlyList<DrawImportError> Errors,
    int RowCount,
    int? HighestDrawNumber);

public sealed record EuroMillionsSyncResult(int YearsFetched, int Added, int Duplicates, IReadOnlyList<DrawImportError> Errors, string? Failure);

public static class EuroMillionsArchiveParser
{
    private static readonly Regex Row = new(@"<tr[^>]*class=""[^""]*resultRow[^""]*""[^>]*>(?<body>.*?)</tr>", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex DateLink = new(@"/resultados/(?<d>\d{2})-(?<m>\d{2})-(?<y>\d{4})", RegexOptions.Compiled);
    private static readonly Regex DrawNumber = new(@"(?<n>\d{1,3})/(?<y>\d{4})", RegexOptions.Compiled);
    private static readonly Regex Ball = new(@"<li[^>]*class=""[^""]*resultBall[^""]*\bball\b[^""]*""[^>]*>\s*(?<v>\d+)\s*</li>", RegexOptions.Compiled);
    private static readonly Regex Star = new(@"<li[^>]*class=""[^""]*resultBall[^""]*lucky-star[^""]*""[^>]*>\s*(?<v>\d+)\s*</li>", RegexOptions.Compiled);

    public static ArchiveParseResult Parse(string html)
    {
        List<EuroMillionsDrawDto> draws = [];
        List<DrawImportError> errors = [];
        int rows = 0;
        int? highest = null;

        foreach (Match row in Row.Matches(html))
        {
            rows++;
            string body = row.Groups["body"].Value;
            Match date = DateLink.Match(body);

            if (!date.Success)
            {
                errors.Add(new DrawImportError(rows, "linha " + rows, "Sem data na linha do arquivo."));
                continue;
            }

            DateOnly day = new(int.Parse(date.Groups["y"].Value, CultureInfo.InvariantCulture), int.Parse(date.Groups["m"].Value, CultureInfo.InvariantCulture), int.Parse(date.Groups["d"].Value, CultureInfo.InvariantCulture));
            string label = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            string afterDate = body[(date.Index + date.Length)..];
            Match number = DrawNumber.Match(afterDate);

            if (number.Success && int.Parse(number.Groups["y"].Value, CultureInfo.InvariantCulture) == day.Year)
            {
                int value = int.Parse(number.Groups["n"].Value, CultureInfo.InvariantCulture);
                highest = highest is null ? value : Math.Max(highest.Value, value);
            }

            int[] numbers = Ball.Matches(body).Select(m => int.Parse(m.Groups["v"].Value, CultureInfo.InvariantCulture)).Order().ToArray();
            int[] stars = Star.Matches(body).Select(m => int.Parse(m.Groups["v"].Value, CultureInfo.InvariantCulture)).Order().ToArray();

            if (EuroMillionsRules.Validate(day, numbers, stars) is { } reason)
            {
                errors.Add(new DrawImportError(rows, label, reason));
                continue;
            }

            draws.Add(new EuroMillionsDrawDto(day, numbers, stars));
        }

        return new ArchiveParseResult(draws, errors, rows, highest);
    }
}

public static class EuroMillionsSchedule
{
    public static DateOnly? LatestExpectedDraw(DateTimeOffset now)
    {
        DateOnly today = DateOnly.FromDateTime(now.UtcDateTime);

        for (int back = 1; back <= 7; back++)
        {
            DateOnly day = today.AddDays(-back);

            if (EuroMillionsRules.IsDrawDay(day))
            {
                return day;
            }
        }

        return null;
    }
}
