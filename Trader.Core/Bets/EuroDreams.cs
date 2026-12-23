using System.Globalization;
using System.Text.RegularExpressions;

namespace Trader.Core.Bets;

public sealed class EuroDreamsDraw
{
    public long Id { get; set; }
    public DateOnly Date { get; set; }
    public int N1 { get; set; }
    public int N2 { get; set; }
    public int N3 { get; set; }
    public int N4 { get; set; }
    public int N5 { get; set; }
    public int N6 { get; set; }
    public int Dream { get; set; }
}

public sealed record EuroDreamsDrawDto(DateOnly Date, IReadOnlyList<int> Numbers, int Dream);

public sealed record DreamsArchiveParseResult(IReadOnlyList<EuroDreamsDrawDto> Draws, IReadOnlyList<DrawImportError> Errors, int RowCount, int? HighestDrawNumber);

public sealed record EuroDreamsStatsDto(
    int Draws,
    DateOnly? FirstDate,
    DateOnly? LastDate,
    IReadOnlyList<FrequencyStat> Numbers,
    UniformityTest? NumbersTest,
    IReadOnlyList<FrequencyStat> Dreams,
    UniformityTest? DreamsTest);

public static class EuroDreamsRules
{
    public static readonly DateOnly FirstDraw = new(2023, 11, 6);

    public static bool IsDrawDay(DateOnly date) => date.DayOfWeek is DayOfWeek.Monday or DayOfWeek.Thursday;

    public static string? Validate(DateOnly date, IReadOnlyList<int> numbers, int dream)
    {
        if (date < FirstDraw)
        {
            return "Antes do primeiro sorteio (06/11/2023).";
        }

        if (!IsDrawDay(date))
        {
            return "Não é um dia de sorteio (segunda ou quinta-feira).";
        }

        if (numbers.Count != 6 || numbers.Any(n => n is < 1 or > 40) || numbers.Distinct().Count() != 6)
        {
            return "Os 6 números têm de ser diferentes e entre 1 e 40.";
        }

        return dream is < 1 or > 5 ? "O número de sonho tem de estar entre 1 e 5." : null;
    }
}

public static class EuroDreamsOdds
{
    public const double JackpotOneIn = 19_191_900;
    public const double TicketPrice = 2.5;
}

public static class TotolotoFacts
{
    public const double JackpotOneIn = 24_789_492;
}

public static class EuroDreamsArchiveParser
{
    private static readonly Regex Row = new(@"<tr[^>]*class=""[^""]*resultRow[^""]*""[^>]*>(?<body>.*?)</tr>", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex DateLink = new(@"/eurodreams/resultados/(?<d>\d{2})-(?<m>\d{2})-(?<y>\d{4})", RegexOptions.Compiled);
    private static readonly Regex DrawNumber = new(@"(?<n>\d{1,3})/(?<y>\d{4})", RegexOptions.Compiled);
    private static readonly Regex Ball = new(@"<li[^>]*class=""[^""]*resultBall[^""]*eurodreams[^""]*\bball\b[^""]*""[^>]*>\s*(?<v>\d+)\s*</li>", RegexOptions.Compiled);
    private static readonly Regex Dream = new(@"<li[^>]*class=""[^""]*resultBall[^""]*eurodreams[^""]*dream-number[^""]*""[^>]*>\s*(?<v>\d+)\s*</li>", RegexOptions.Compiled);

    public static DreamsArchiveParseResult Parse(string html)
    {
        List<EuroDreamsDrawDto> draws = [];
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
            Match number = DrawNumber.Match(body[(date.Index + date.Length)..]);

            if (number.Success && int.Parse(number.Groups["y"].Value, CultureInfo.InvariantCulture) == day.Year)
            {
                int value = int.Parse(number.Groups["n"].Value, CultureInfo.InvariantCulture);
                highest = highest is null ? value : Math.Max(highest.Value, value);
            }

            int[] numbers = Ball.Matches(body).Select(m => int.Parse(m.Groups["v"].Value, CultureInfo.InvariantCulture)).Order().ToArray();
            int[] dreams = Dream.Matches(body).Select(m => int.Parse(m.Groups["v"].Value, CultureInfo.InvariantCulture)).ToArray();

            if (dreams.Length != 1)
            {
                errors.Add(new DrawImportError(rows, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), "Falta o número de sonho."));
                continue;
            }

            if (EuroDreamsRules.Validate(day, numbers, dreams[0]) is { } reason)
            {
                errors.Add(new DrawImportError(rows, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), reason));
                continue;
            }

            draws.Add(new EuroDreamsDrawDto(day, numbers, dreams[0]));
        }

        return new DreamsArchiveParseResult(draws, errors, rows, highest);
    }
}

public static class EuroDreamsSchedule
{
    public static DateOnly? LatestExpectedDraw(DateTimeOffset now)
    {
        DateOnly today = DateOnly.FromDateTime(now.UtcDateTime);

        for (int back = 1; back <= 7; back++)
        {
            if (EuroDreamsRules.IsDrawDay(today.AddDays(-back)))
            {
                return today.AddDays(-back);
            }
        }

        return null;
    }
}

public static class EuroDreamsStats
{
    private const int MinDrawsForTest = 100;

    public static EuroDreamsStatsDto Calculate(IReadOnlyList<EuroDreamsDrawDto> draws)
    {
        if (draws.Count == 0)
        {
            return new EuroDreamsStatsDto(0, null, null, [], null, [], null);
        }

        IReadOnlyList<FrequencyStat> numbers = Frequencies(draws, d => d.Numbers, 40, draws.Count * 6.0 / 40);
        IReadOnlyList<FrequencyStat> dreams = Frequencies(draws, d => [d.Dream], 5, draws.Count / 5.0);

        return new EuroDreamsStatsDto(draws.Count, draws.Min(d => d.Date), draws.Max(d => d.Date), numbers, Test(numbers, draws.Count, 40, 6), dreams, Test(dreams, draws.Count, 5, 1));
    }

    private static List<FrequencyStat> Frequencies(IReadOnlyList<EuroDreamsDrawDto> draws, Func<EuroDreamsDrawDto, IReadOnlyList<int>> pick, int max, double expected) =>
        Enumerable.Range(1, max)
            .Select(value =>
            {
                List<EuroDreamsDrawDto> hits = draws.Where(d => pick(d).Contains(value)).ToList();
                return new FrequencyStat(value, hits.Count, expected, hits.Count == 0 ? null : hits.Max(d => d.Date));
            })
            .ToList();

    private static UniformityTest? Test(IReadOnlyList<FrequencyStat> stats, int draws, int pool, int picksPerDraw)
    {
        if (draws < MinDrawsForTest)
        {
            return null;
        }

        int degreesOfFreedom = pool - 1;
        double chi = ChiSquare.Statistic(stats, pool, picksPerDraw);
        double p = ChiSquare.UpperTail(chi, degreesOfFreedom);
        string reading = p >= 0.05
            ? "Compatível com um sorteio justo: as diferenças entre números são as que o acaso produz."
            : "Valor baixo, mas ao olhar para vários testes é normal que um em vinte dê abaixo de 0,05 só por acaso. Não é sinal de padrão aproveitável.";

        return new UniformityTest(chi, degreesOfFreedom, p, reading);
    }
}
