using System.Globalization;
using System.Text.RegularExpressions;

namespace Trader.Core.Bets;

public sealed class EuroMillionsDraw
{
    public long Id { get; set; }
    public DateOnly Date { get; set; }
    public int N1 { get; set; }
    public int N2 { get; set; }
    public int N3 { get; set; }
    public int N4 { get; set; }
    public int N5 { get; set; }
    public int S1 { get; set; }
    public int S2 { get; set; }
}

public sealed record EuroMillionsDrawDto(DateOnly Date, IReadOnlyList<int> Numbers, IReadOnlyList<int> Stars);

public sealed record AddDrawRequest(DateOnly Date, IReadOnlyList<int> Numbers, IReadOnlyList<int> Stars);

public sealed record DrawImportError(int Line, string Text, string Reason);

public sealed record DrawImportResult(int Added, int Duplicates, IReadOnlyList<DrawImportError> Errors);

public static class EuroMillionsRules
{
    public static readonly DateOnly FirstDraw = new(2004, 2, 13);
    public static readonly DateOnly TuesdayStart = new(2011, 5, 10);
    public static readonly DateOnly TwelveStarStart = new(2016, 9, 24);

    public static int MaxStar(DateOnly date) => date < TuesdayStart ? 9 : date < TwelveStarStart ? 11 : 12;

    public static bool IsDrawDay(DateOnly date) =>
        date.DayOfWeek == DayOfWeek.Friday || (date >= TuesdayStart && date.DayOfWeek == DayOfWeek.Tuesday);

    public static string? Validate(DateOnly date, IReadOnlyList<int> numbers, IReadOnlyList<int> stars)
    {
        if (date < FirstDraw)
        {
            return "Antes do primeiro sorteio (13/02/2004).";
        }

        if (!IsDrawDay(date))
        {
            return date < TuesdayStart
                ? "Não é um dia de sorteio (antes de 10/05/2011 só havia sorteio à sexta-feira)."
                : "Não é um dia de sorteio (terça ou sexta-feira).";
        }

        if (numbers.Count != 5 || stars.Count != 2)
        {
            return "São precisos 5 números e 2 estrelas.";
        }

        if (numbers.Any(n => n is < 1 or > 50) || numbers.Distinct().Count() != 5)
        {
            return "Os 5 números têm de ser diferentes e entre 1 e 50.";
        }

        int maxStar = MaxStar(date);

        if (stars.Any(s => s < 1 || s > maxStar) || stars.Distinct().Count() != 2)
        {
            return $"As 2 estrelas têm de ser diferentes e entre 1 e {maxStar} nessa data.";
        }

        return null;
    }
}

public static class EuroMillionsParser
{
    private static readonly Regex[] DatePatterns =
    [
        new(@"\b\d{4}-\d{2}-\d{2}\b", RegexOptions.Compiled),
        new(@"\b\d{1,2}/\d{1,2}/\d{4}\b", RegexOptions.Compiled),
        new(@"\b\d{1,2}-[A-Za-z]{3,9}-\d{4}\b", RegexOptions.Compiled),
        new(@"\b\d{1,2}(?:st|nd|rd|th)?\s+[A-Za-z]{3,9}\.?\s+\d{4}\b", RegexOptions.Compiled)
    ];

    private static readonly string[] DateFormats =
    [
        "yyyy-MM-dd", "d/M/yyyy", "d-MMM-yyyy", "d-MMMM-yyyy", "d MMM yyyy", "d MMMM yyyy"
    ];

    public static (IReadOnlyList<EuroMillionsDrawDto> Draws, IReadOnlyList<DrawImportError> Errors) Parse(string text)
    {
        List<EuroMillionsDrawDto> draws = [];
        List<DrawImportError> errors = [];
        string[] lines = text.Split('\n');
        bool seenContent = false;

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();

            if (line.Length == 0)
            {
                continue;
            }

            bool first = !seenContent;
            seenContent = true;

            if (!TryFindDate(line, out DateOnly date, out int end))
            {
                if (!first)
                {
                    errors.Add(new DrawImportError(i + 1, Shorten(line), "Não encontrei uma data."));
                }

                continue;
            }

            List<int> ints = Regex.Matches(line[end..], @"\d+").Select(m => int.Parse(m.Value, CultureInfo.InvariantCulture)).Take(7).ToList();

            if (ints.Count < 7)
            {
                errors.Add(new DrawImportError(i + 1, Shorten(line), "Faltam números (são precisos 5 números e 2 estrelas a seguir à data)."));
                continue;
            }

            int[] numbers = ints.Take(5).Order().ToArray();
            int[] stars = ints.Skip(5).Order().ToArray();

            if (EuroMillionsRules.Validate(date, numbers, stars) is { } reason)
            {
                errors.Add(new DrawImportError(i + 1, Shorten(line), reason));
                continue;
            }

            draws.Add(new EuroMillionsDrawDto(date, numbers, stars));
        }

        return (draws, errors);
    }

    private static bool TryFindDate(string line, out DateOnly date, out int end)
    {
        Match? best = null;

        foreach (Regex pattern in DatePatterns)
        {
            Match match = pattern.Match(line);

            if (match.Success && (best is null || match.Index < best.Index))
            {
                best = match;
            }
        }

        date = default;
        end = 0;

        if (best is null)
        {
            return false;
        }

        string token = Regex.Replace(best.Value, @"(?<=\d)(st|nd|rd|th)", string.Empty).Replace(".", string.Empty);

        if (!DateTime.TryParseExact(token, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed))
        {
            return false;
        }

        date = DateOnly.FromDateTime(parsed);
        end = best.Index + best.Length;
        return true;
    }

    private static string Shorten(string line) => line.Length <= 80 ? line : line[..80] + "…";
}

public sealed record FrequencyStat(int Value, int Count, double Expected, DateOnly? LastSeen);

public sealed record UniformityTest(double ChiSquare, int DegreesOfFreedom, double PValue, string Reading);

public sealed record EuroMillionsStatsDto(
    int Draws,
    DateOnly? FirstDate,
    DateOnly? LastDate,
    IReadOnlyList<FrequencyStat> Numbers,
    UniformityTest? NumbersTest,
    int StarDraws,
    IReadOnlyList<FrequencyStat> Stars,
    UniformityTest? StarsTest);

public static class EuroMillionsStats
{
    private const int MinDrawsForTest = 100;

    public static EuroMillionsStatsDto Calculate(IReadOnlyList<EuroMillionsDrawDto> draws)
    {
        if (draws.Count == 0)
        {
            return new EuroMillionsStatsDto(0, null, null, [], null, 0, [], null);
        }

        List<EuroMillionsDrawDto> starEra = draws.Where(d => d.Date >= EuroMillionsRules.TwelveStarStart).ToList();

        IReadOnlyList<FrequencyStat> numbers = Frequencies(draws, d => d.Numbers, 50, draws.Count * 5.0 / 50);
        IReadOnlyList<FrequencyStat> stars = Frequencies(starEra, d => d.Stars, 12, starEra.Count * 2.0 / 12);

        return new EuroMillionsStatsDto(
            draws.Count,
            draws.Min(d => d.Date),
            draws.Max(d => d.Date),
            numbers,
            Test(numbers, draws.Count, 50, 5),
            starEra.Count,
            stars,
            Test(stars, starEra.Count, 12, 2));
    }

    private static List<FrequencyStat> Frequencies(IReadOnlyList<EuroMillionsDrawDto> draws, Func<EuroMillionsDrawDto, IReadOnlyList<int>> pick, int max, double expected) =>
        Enumerable.Range(1, max)
            .Select(value =>
            {
                List<EuroMillionsDrawDto> hits = draws.Where(d => pick(d).Contains(value)).ToList();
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

public static class ChiSquare
{
    /// <summary>
    /// Pearson statistic for counts of numbers drawn without replacement inside the same draw. Because the picks in one draw are
    /// negatively correlated, the plain statistic has expected value (pool - picks) instead of (pool - 1) degrees of freedom,
    /// so it is rescaled by (pool - 1) / (pool - picks) before the p-value is read.
    /// </summary>
    public static double Statistic(IReadOnlyList<FrequencyStat> stats, int pool, int picksPerDraw)
    {
        double raw = stats.Sum(s => (s.Count - s.Expected) * (s.Count - s.Expected) / s.Expected);
        return raw * (pool - 1) / (pool - picksPerDraw);
    }

    public static double UpperTail(double chi, int degreesOfFreedom) => GammaQ(degreesOfFreedom / 2.0, chi / 2.0);

    private static double GammaQ(double a, double x)
    {
        if (x <= 0)
        {
            return 1;
        }

        return x < a + 1 ? 1 - GammaPSeries(a, x) : GammaQFraction(a, x);
    }

    private static double GammaPSeries(double a, double x)
    {
        double sum = 1 / a;
        double term = sum;

        for (int n = 1; n < 500; n++)
        {
            term *= x / (a + n);
            sum += term;

            if (Math.Abs(term) < Math.Abs(sum) * 1e-14)
            {
                break;
            }
        }

        return sum * Math.Exp(-x + a * Math.Log(x) - LogGamma(a));
    }

    private static double GammaQFraction(double a, double x)
    {
        const double tiny = 1e-300;
        double b = x + 1 - a;
        double c = 1 / tiny;
        double d = 1 / b;
        double h = d;

        for (int i = 1; i < 500; i++)
        {
            double an = -i * (i - a);
            b += 2;
            d = an * d + b;
            d = Math.Abs(d) < tiny ? tiny : d;
            c = b + an / c;
            c = Math.Abs(c) < tiny ? tiny : c;
            d = 1 / d;
            double delta = d * c;
            h *= delta;

            if (Math.Abs(delta - 1) < 1e-14)
            {
                break;
            }
        }

        return Math.Exp(-x + a * Math.Log(x) - LogGamma(a)) * h;
    }

    private static double LogGamma(double x)
    {
        double[] coefficients =
        [
            76.18009172947146, -86.50532032941677, 24.01409824083091,
            -1.231739572450155, 0.1208650973866179e-2, -0.5395239384953e-5
        ];
        double y = x;
        double tmp = x + 5.5;
        tmp -= (x + 0.5) * Math.Log(tmp);
        double series = 1.000000000190015;

        foreach (double coefficient in coefficients)
        {
            series += coefficient / ++y;
        }

        return -tmp + Math.Log(2.5066282746310005 * series / x);
    }
}

public sealed record PrizeTier(int Numbers, int Stars, double Probability)
{
    public double OneIn => 1 / Probability;
}

public static class EuroMillionsOdds
{
    public const double JackpotOneIn = 139_838_160;

    private static readonly (int Numbers, int Stars)[] TierMatches =
    [
        (5, 2), (5, 1), (5, 0), (4, 2), (4, 1), (3, 2), (4, 0), (2, 2), (3, 1), (3, 0), (1, 2), (2, 1), (2, 0)
    ];

    public static IReadOnlyList<PrizeTier> Tiers { get; } = TierMatches.Select(t => new PrizeTier(t.Numbers, t.Stars, Probability(t.Numbers, t.Stars))).ToList();

    public static double NoPrize => 1 - Tiers.Sum(t => t.Probability);

    public static double Probability(int numbers, int stars) =>
        Choose(5, numbers) * Choose(45, 5 - numbers) / Choose(50, 5) * (Choose(2, stars) * Choose(10, 2 - stars) / Choose(12, 2));

    private static double Choose(int n, int k)
    {
        if (k < 0 || k > n)
        {
            return 0;
        }

        double result = 1;

        for (int i = 1; i <= k; i++)
        {
            result = result * (n - k + i) / i;
        }

        return Math.Round(result);
    }

    public static (int[] Numbers, int[] Stars) RandomTicket(Random random)
    {
        int[] numbers = Enumerable.Range(1, 50).OrderBy(_ => random.Next()).Take(5).Order().ToArray();
        int[] stars = Enumerable.Range(1, 12).OrderBy(_ => random.Next()).Take(2).Order().ToArray();
        return (numbers, stars);
    }
}
