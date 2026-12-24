using System.Globalization;
using System.Text.Json;

namespace Trader.Core.Bets;

public sealed record ReferencePrice(DateTimeOffset Start, string Home, string Away, OutcomeProbabilities Fair, string Source, int Books, DateTimeOffset At);

public sealed record BookPrice(string Source, double Home, double Draw, double Away, DateTimeOffset At)
{
    public double this[int outcome] => outcome switch { 0 => Home, 1 => Draw, _ => Away };
}

public sealed class ValueSignal
{
    public long Id { get; set; }
    public long MatchId { get; set; }
    public ForecastMatch Match { get; set; } = null!;
    public int Outcome { get; set; }
    public string Source { get; set; } = string.Empty;
    public double Price { get; set; }
    public double FairProbability { get; set; }
    public string Reference { get; set; } = string.Empty;
    public int Books { get; set; }
    public DateTimeOffset FirstSeenAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
}

public sealed record ValueSignalDto(
    long Id,
    string Competition,
    string Home,
    string Away,
    DateTimeOffset Start,
    int Outcome,
    string Source,
    double Price,
    double FairPrice,
    double Edge,
    string Reference,
    int Books,
    DateTimeOffset LastSeenAt,
    bool Fresh);

public sealed record RadarTrackRecord(int Signals, int Settled, double? Roi, double? RoiMargin, int ClosingCount, double? ClosingValue, string Verdict);

public sealed record RadarOverview(bool Configured, string? Note, DateTimeOffset? ReferenceAt, int? CreditsLeft, IReadOnlyList<ValueSignalDto> Signals, RadarTrackRecord Track);

public static class ValueRadar
{
    public const double MinEdge = 0.03;
    // A bigger gap is almost always another match, another market or an old price.
    public const double MaxEdge = 0.15;
    public const double MaxPrice = 8;
    public const int MinSettled = 200;
    public static readonly TimeSpan MaxGap = TimeSpan.FromMinutes(60);

    public static IReadOnlyList<ValueSignal> Find(IReadOnlyList<BookPrice> prices, ReferencePrice reference, DateTimeOffset now)
    {
        if (now - reference.At > MaxGap)
        {
            return [];
        }

        List<BookPrice> current = prices.Where(p => now - p.At <= MaxGap && (p.At - reference.At).Duration() <= MaxGap).ToList();

        return Enumerable.Range(0, 3)
            .Select(outcome => (Outcome: outcome, Best: current.MaxBy(p => p[outcome])))
            .Where(x => x.Best is not null && x.Best[x.Outcome] <= MaxPrice && Edge(x.Best[x.Outcome], reference.Fair[x.Outcome]) is >= MinEdge and <= MaxEdge)
            .Select(x => new ValueSignal
            {
                Outcome = x.Outcome,
                Source = x.Best!.Source,
                Price = x.Best[x.Outcome],
                FairProbability = reference.Fair[x.Outcome],
                Reference = reference.Source,
                Books = reference.Books,
                FirstSeenAt = now,
                LastSeenAt = now
            })
            .ToList();
    }

    public static double Edge(double price, double probability) => price * probability - 1;

    public static ReferencePrice? Match(ForecastMatch match, IEnumerable<ReferencePrice> references)
    {
        List<ReferencePrice> candidates = references
            .Where(r => (r.Start - match.Start).Duration() <= OddsMatcher.KickoffTolerance && OddsMatcher.SameTeam(match.Home, r.Home) && OddsMatcher.SameTeam(match.Away, r.Away))
            .Take(2)
            .ToList();

        return candidates.Count == 1 ? candidates[0] : null;
    }

    public static ValueSignalDto ToDto(ValueSignal signal, DateTimeOffset now) =>
        new(signal.Id, signal.Match.Competition, signal.Match.Home, signal.Match.Away, signal.Match.Start, signal.Outcome, signal.Source, signal.Price,
            1 / signal.FairProbability, Edge(signal.Price, signal.FairProbability), signal.Reference, signal.Books, signal.LastSeenAt, now - signal.LastSeenAt <= MaxGap);

    public static RadarTrackRecord Track(IReadOnlyList<ValueSignal> signals)
    {
        List<ValueSignal> settled = signals.Where(s => !s.Match.Voided && s.Match.HomeGoals is not null && s.Match.AwayGoals is not null).ToList();
        List<double> returns = settled.Select(s => ForecastArena.OutcomeOf(s.Match) == s.Outcome ? s.Price - 1 : -1).ToList();
        List<double> closing = settled.Select(ClosingValue).OfType<double>().ToList();
        double? roi = returns.Count > 0 ? returns.Average() : null;
        double? margin = ForecastArena.Margin(returns);

        return new RadarTrackRecord(signals.Count, settled.Count, roi, margin, closing.Count, closing.Count > 0 ? closing.Average() : null, Verdict(settled.Count, roi, margin));
    }

    private static double? ClosingValue(ValueSignal signal) =>
        ForecastArena.Closing(signal.Match) is { } close ? Edge(signal.Price, close[signal.Outcome]) : null;

    private static string Verdict(int settled, double? roi, double? margin)
    {
        if (settled < MinSettled)
        {
            return $"Cedo demais: {settled} de {MinSettled} sinais resolvidos.";
        }

        if (roi - margin > 0)
        {
            return "Positivo no papel, acima da margem de incerteza.";
        }

        return roi + margin < 0 ? "Negativo no papel: não uses estes sinais." : "Ainda não se distingue da sorte.";
    }
}

public static class ReferenceOddsParser
{
    public const string SharpBook = "pinnacle";
    public const string SharpName = "Pinnacle";
    public const string ConsensusName = "Média de casas";
    public const int MinBooks = 5;
    private const string ResultMarket = "h2h";

    public static IReadOnlyList<ReferencePrice> Parse(string json, DateTimeOffset at)
    {
        using JsonDocument document = JsonDocument.Parse(json);

        return document.RootElement.ValueKind == JsonValueKind.Array
            ? document.RootElement.EnumerateArray().Select(e => Read(e, at)).OfType<ReferencePrice>().ToList()
            : [];
    }

    private static ReferencePrice? Read(JsonElement item, DateTimeOffset at)
    {
        string home = Text(item, "home_team");
        string away = Text(item, "away_team");

        if (home.Length == 0 || away.Length == 0
            || !DateTimeOffset.TryParse(Text(item, "commence_time"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset start)
            || !item.TryGetProperty("bookmakers", out JsonElement bookmakers) || bookmakers.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        Dictionary<string, OutcomeProbabilities> books = [];

        foreach (JsonElement book in bookmakers.EnumerateArray())
        {
            if (Text(book, "key") is { Length: > 0 } key && Fair(book, home, away) is { } fair)
            {
                books[key] = fair;
            }
        }

        if (books.TryGetValue(SharpBook, out OutcomeProbabilities? sharp))
        {
            return new ReferencePrice(start, home, away, sharp, SharpName, 1, at);
        }

        if (books.Count < MinBooks)
        {
            return null;
        }

        double[] medians = Enumerable.Range(0, 3).Select(i => Median(books.Values.Select(b => b[i]))).ToArray();
        double sum = medians.Sum();
        return new ReferencePrice(start, home, away, new OutcomeProbabilities(medians[0] / sum, medians[1] / sum, medians[2] / sum), ConsensusName, books.Count, at);
    }

    private static OutcomeProbabilities? Fair(JsonElement book, string home, string away)
    {
        if (!book.TryGetProperty("markets", out JsonElement markets) || markets.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (JsonElement market in markets.EnumerateArray())
        {
            if (Text(market, "key") != ResultMarket || !market.TryGetProperty("outcomes", out JsonElement outcomes) || outcomes.ValueKind != JsonValueKind.Array || outcomes.GetArrayLength() != 3)
            {
                continue;
            }

            double? homePrice = null;
            double? drawPrice = null;
            double? awayPrice = null;

            foreach (JsonElement outcome in outcomes.EnumerateArray())
            {
                double price = outcome.TryGetProperty("price", out JsonElement p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : 0;
                string name = Text(outcome, "name");

                if (name == home)
                {
                    homePrice = price;
                }
                else if (name == away)
                {
                    awayPrice = price;
                }
                else
                {
                    drawPrice = price;
                }
            }

            return homePrice is { } h && drawPrice is { } d && awayPrice is { } a ? FairOdds.FromOdds(h, d, a) : null;
        }

        return null;
    }

    private static double Median(IEnumerable<double> values)
    {
        double[] sorted = values.Order().ToArray();
        int middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;
}

public static class ReferenceLeagues
{
    private static readonly (string Sport, string[] Names, string[] Excluded)[] Leagues =
    [
        ("soccer_portugal_primeira_liga", ["primeira liga", "liga portugal"], ["liga portugal 2"]),
        ("soccer_epl", ["premier league"], ["russia", "ucrania", "escocia", "egito", "israel", "gales", "irlanda", "sub 21", "u21"]),
        ("soccer_efl_champ", ["championship"], ["escocia"]),
        ("soccer_spain_la_liga", ["la liga", "laliga"], ["liga 2", "laliga 2"]),
        ("soccer_italy_serie_a", ["serie a"], ["brasil", "equador", "feminin"]),
        ("soccer_germany_bundesliga", ["bundesliga"], ["2 bundesliga", "bundesliga 2", "austria", "feminin"]),
        ("soccer_france_ligue_one", ["ligue 1"], ["tunisia", "argelia", "costa do marfim"]),
        ("soccer_netherlands_eredivisie", ["eredivisie"], ["feminin"])
    ];

    public static string? SportFor(string competition)
    {
        string name = $" {TeamNames.Plain(competition)} ";

        return Leagues
            .Where(l => l.Names.Any(n => name.Contains($" {n} ", StringComparison.Ordinal)) && !l.Excluded.Any(e => name.Contains($" {e}", StringComparison.Ordinal)))
            .Select(l => l.Sport)
            .FirstOrDefault();
    }
}
