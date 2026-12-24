namespace Trader.Core.Bets;

public enum ForecasterKind
{
    Market,
    Ratings,
    News,
    Random,
    Mine
}

public sealed class ForecastMatch
{
    public long Id { get; set; }
    public string EventId { get; set; } = string.Empty;
    public string Source { get; set; } = string.Empty;
    public string Competition { get; set; } = string.Empty;
    public string Home { get; set; } = string.Empty;
    public string Away { get; set; } = string.Empty;
    public DateTimeOffset Start { get; set; }
    public double HomeOdds { get; set; }
    public double DrawOdds { get; set; }
    public double AwayOdds { get; set; }
    public DateTimeOffset OddsAt { get; set; }
    public int? HomeGoals { get; set; }
    public int? AwayGoals { get; set; }
    public bool Voided { get; set; }
    public bool ManualResult { get; set; }
    public List<MatchForecast> Forecasts { get; set; } = [];
}

public sealed class MatchForecast
{
    public long Id { get; set; }
    public long MatchId { get; set; }
    public ForecasterKind Forecaster { get; set; }
    public string UserId { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public double Home { get; set; }
    public double Draw { get; set; }
    public double Away { get; set; }
    public double HomeOdds { get; set; }
    public double DrawOdds { get; set; }
    public double AwayOdds { get; set; }
    public string? Reason { get; set; }
    public string? Evidence { get; set; }
}

public sealed record OutcomeProbabilities(double Home, double Draw, double Away)
{
    public double Max => Math.Max(Home, Math.Max(Draw, Away));

    public double this[int outcome] => outcome switch { 0 => Home, 1 => Draw, _ => Away };

    public int MostLikely => Home >= Draw && Home >= Away ? 0 : Away >= Draw ? 2 : 1;
}

public sealed record ScoreLine(int Home, int Away, double Probability);

public sealed record GoalForecast(double ExpectedHome, double ExpectedAway, double Over25, double BothScore, IReadOnlyList<ScoreLine> TopScores);

public sealed record MatchForecastDto(
    long Id,
    string Source,
    string Competition,
    string Home,
    string Away,
    DateTimeOffset Start,
    double HomeOdds,
    double DrawOdds,
    double AwayOdds,
    OutcomeProbabilities Market,
    GoalForecast Goals,
    OutcomeProbabilities? Ratings,
    NewsForecastDto? News,
    OutcomeProbabilities? Mine,
    string Reading);

public sealed record ArenaStanding(
    ForecasterKind Forecaster,
    int Matches,
    double? HitRate,
    double? LogLoss,
    double? MarketGap,
    double? GapMargin,
    int PaperBets,
    double? Roi,
    double? RoiMargin,
    int ClosingBets,
    double? ClosingValue,
    string Verdict);

public sealed record ForecastResultDto(long Id, string Competition, string Home, string Away, DateTimeOffset Start, int? HomeGoals, int? AwayGoals, bool Voided, bool Manual, OutcomeProbabilities? Market);

public sealed record ForecastOverview(
    IReadOnlyList<MatchForecastDto> Upcoming,
    IReadOnlyList<ArenaStanding> Arena,
    RadarOverview Radar,
    bool NewsEnabled,
    IReadOnlyList<ForecastResultDto> Awaiting,
    IReadOnlyList<ForecastResultDto> Recent,
    bool ResultsFeedConfigured,
    string? ResultsFeedNote,
    string? OddsFailure,
    string? PlacardNote);

public sealed record SaveForecastRequest(double Home, double Draw, double Away);

public sealed record SaveMatchResultRequest(int? HomeGoals, int? AwayGoals, bool Voided);

public static class FairOdds
{
    private const int Iterations = 50;

    // Power method: closer to real outcomes than proportional scaling because the margin weighs more on outsiders.
    public static OutcomeProbabilities? FromOdds(double home, double draw, double away)
    {
        double[] implied = [1 / home, 1 / draw, 1 / away];

        if (new[] { home, draw, away }.Any(o => !double.IsFinite(o) || o <= 1))
        {
            return null;
        }

        double low = 0.5;
        double high = 2;

        for (int i = 0; i < Iterations; i++)
        {
            double middle = (low + high) / 2;

            if (implied.Sum(q => Math.Pow(q, middle)) > 1)
            {
                low = middle;
            }
            else
            {
                high = middle;
            }
        }

        double[] fair = implied.Select(q => Math.Pow(q, high)).ToArray();
        double sum = fair.Sum();
        return new OutcomeProbabilities(fair[0] / sum, fair[1] / sum, fair[2] / sum);
    }
}

public static class GoalModel
{
    // Low-score correlation, chosen on 2012-2018 matches and checked on later seasons.
    private const double Correlation = -0.05;
    private const int MaxGoals = 10;
    private const int Iterations = 24;
    private const int TopScoreCount = 3;

    public static GoalForecast FromOutcome(OutcomeProbabilities outcome)
    {
        (double home, double away) = Solve(outcome);
        double[,] matrix = Matrix(home, away);
        List<ScoreLine> scores = [];

        for (int h = 0; h <= MaxGoals; h++)
        {
            for (int a = 0; a <= MaxGoals; a++)
            {
                scores.Add(new ScoreLine(h, a, matrix[h, a]));
            }
        }

        return new GoalForecast(
            home,
            away,
            scores.Where(s => s.Home + s.Away > 2).Sum(s => s.Probability),
            scores.Where(s => s.Home > 0 && s.Away > 0).Sum(s => s.Probability),
            scores.OrderByDescending(s => s.Probability).Take(TopScoreCount).ToList());
    }

    public static OutcomeProbabilities Outcome(double home, double away)
    {
        double[,] matrix = Matrix(home, away);
        double win = 0;
        double draw = 0;

        for (int h = 0; h <= MaxGoals; h++)
        {
            draw += matrix[h, h];

            for (int a = 0; a < h; a++)
            {
                win += matrix[h, a];
            }
        }

        return new OutcomeProbabilities(win, draw, 1 - win - draw);
    }

    private static (double Home, double Away) Solve(OutcomeProbabilities target)
    {
        double lowTotal = 0.6;
        double highTotal = 7;
        double total = 0;
        double share = 0;

        for (int i = 0; i < Iterations; i++)
        {
            total = (lowTotal + highTotal) / 2;
            double lowShare = 0.02;
            double highShare = 0.98;
            OutcomeProbabilities current = target;

            for (int j = 0; j < Iterations; j++)
            {
                share = (lowShare + highShare) / 2;
                current = Outcome(total * share, total * (1 - share));

                if (current.Home - current.Away < target.Home - target.Away)
                {
                    lowShare = share;
                }
                else
                {
                    highShare = share;
                }
            }

            if (current.Draw > target.Draw)
            {
                lowTotal = total;
            }
            else
            {
                highTotal = total;
            }
        }

        return (total * share, total * (1 - share));
    }

    private static double[,] Matrix(double home, double away)
    {
        double[] h = Poisson(home);
        double[] a = Poisson(away);
        double[,] matrix = new double[MaxGoals + 1, MaxGoals + 1];
        double sum = 0;

        for (int i = 0; i <= MaxGoals; i++)
        {
            for (int j = 0; j <= MaxGoals; j++)
            {
                double adjustment = (i, j) switch
                {
                    (0, 0) => 1 - home * away * Correlation,
                    (0, 1) => 1 + home * Correlation,
                    (1, 0) => 1 + away * Correlation,
                    (1, 1) => 1 - Correlation,
                    _ => 1
                };
                matrix[i, j] = h[i] * a[j] * adjustment;
                sum += matrix[i, j];
            }
        }

        for (int i = 0; i <= MaxGoals; i++)
        {
            for (int j = 0; j <= MaxGoals; j++)
            {
                matrix[i, j] /= sum;
            }
        }

        return matrix;
    }

    private static double[] Poisson(double mean)
    {
        double[] result = new double[MaxGoals + 1];
        result[0] = Math.Exp(-mean);

        for (int i = 1; i <= MaxGoals; i++)
        {
            result[i] = result[i - 1] * mean / i;
        }

        return result;
    }
}

public sealed record FootballFixture(string Competition, DateTimeOffset Start, int HomeId, string Home, string HomeShort, int AwayId, string Away, string AwayShort, int? HomeGoals, int? AwayGoals);

public sealed class TeamRatings
{
    public const int MinMatches = 8;
    private const double LearningRate = 0.02;
    private const double LeagueRate = 0.002;

    private readonly Dictionary<int, Team> _teams = [];
    private readonly Dictionary<string, League> _leagues = [];

    public static TeamRatings Build(IEnumerable<FootballFixture> fixtures)
    {
        TeamRatings ratings = new();

        foreach (FootballFixture fixture in fixtures.Where(f => f.HomeGoals is not null && f.AwayGoals is not null).OrderBy(f => f.Start))
        {
            ratings.Learn(fixture);
        }

        return ratings;
    }

    public OutcomeProbabilities? Predict(FootballFixture fixture)
    {
        if (!_leagues.TryGetValue(fixture.Competition, out League? league)
            || !_teams.TryGetValue(fixture.HomeId, out Team? home)
            || !_teams.TryGetValue(fixture.AwayId, out Team? away)
            || Math.Min(home.Matches, away.Matches) < MinMatches)
        {
            return null;
        }

        (double homeGoals, double awayGoals) = Expected(league, home, away);
        return GoalModel.Outcome(homeGoals, awayGoals);
    }

    private void Learn(FootballFixture fixture)
    {
        League league = GetOrAdd(_leagues, fixture.Competition);
        Team home = GetOrAdd(_teams, fixture.HomeId);
        Team away = GetOrAdd(_teams, fixture.AwayId);
        (double expectedHome, double expectedAway) = Expected(league, home, away);
        double homeError = fixture.HomeGoals!.Value - expectedHome;
        double awayError = fixture.AwayGoals!.Value - expectedAway;
        double homeRate = Rate(home);
        double awayRate = Rate(away);

        home.Attack += homeRate * homeError;
        away.Defence -= awayRate * homeError;
        away.Attack += awayRate * awayError;
        home.Defence -= homeRate * awayError;
        league.Base += LeagueRate * (homeError + awayError);
        league.HomeEdge += LeagueRate * (homeError - awayError);
        home.Matches++;
        away.Matches++;
    }

    private static (double Home, double Away) Expected(League league, Team home, Team away) =>
        (Goals(league.Base + league.HomeEdge + home.Attack - away.Defence), Goals(league.Base + away.Attack - home.Defence));

    private static double Goals(double value) => Math.Exp(Math.Clamp(value, -2, 1.6));

    // New teams learn faster until there is enough history.
    private static double Rate(Team team) => LearningRate * (1 + 2 * Math.Exp(-team.Matches / 8.0));

    private static TValue GetOrAdd<TKey, TValue>(Dictionary<TKey, TValue> source, TKey key) where TKey : notnull where TValue : new()
    {
        if (!source.TryGetValue(key, out TValue? value))
        {
            value = new TValue();
            source[key] = value;
        }

        return value;
    }

    private sealed class Team
    {
        public double Attack { get; set; }
        public double Defence { get; set; }
        public int Matches { get; set; }
    }

    private sealed class League
    {
        public double Base { get; set; } = 0.15;
        public double HomeEdge { get; set; } = 0.25;
    }
}

public static class RandomForecaster
{
    public static OutcomeProbabilities Predict(string eventId)
    {
        Random random = new(StableHash(eventId));
        double[] weights = Enumerable.Range(0, 3).Select(_ => -Math.Log(1 - random.NextDouble()) + 1e-3).ToArray();
        double sum = weights.Sum();
        return new OutcomeProbabilities(weights[0] / sum, weights[1] / sum, weights[2] / sum);
    }

    // string.GetHashCode changes on every run, so it cannot seed a reproducible control.
    private static int StableHash(string value) => value.Aggregate(17, (hash, c) => unchecked(hash * 31 + c));
}

public static class ForecastValidator
{
    public const double MinProbability = 0.01;
    private const double SumTolerance = 0.005;
    private const int MaxGoals = 30;

    public static string? Validate(SaveForecastRequest request)
    {
        double[] values = [request.Home, request.Draw, request.Away];

        if (values.Any(v => !double.IsFinite(v) || v < MinProbability))
        {
            return "Cada resultado precisa de pelo menos 1%: em futebol nada é impossível.";
        }

        return Math.Abs(values.Sum() - 1) > SumTolerance ? "As três percentagens têm de somar 100%." : null;
    }

    public static string? Validate(SaveMatchResultRequest request)
    {
        if (request.Voided)
        {
            return null;
        }

        return request.HomeGoals is >= 0 and <= MaxGoals && request.AwayGoals is >= 0 and <= MaxGoals
            ? null
            : "Indica os golos das duas equipas (tempo regulamentar).";
    }
}

public static class ForecastReading
{
    private const double ClearFavourite = 0.60;
    private const double SlightFavourite = 0.45;

    public static string For(string home, string away, OutcomeProbabilities market)
    {
        if (market.Max < SlightFavourite)
        {
            return "Jogo equilibrado: nenhum resultado se destaca.";
        }

        string favourite = market.MostLikely switch { 0 => home, 2 => away, _ => "Empate" };
        double misses = (1 - market.Max) * 10;

        return market.Max >= ClearFavourite
            ? $"Favorito claro: {favourite}. Mesmo assim falha cerca de {misses:0} em cada 10 vezes."
            : $"Favorito ligeiro: {favourite}. Falha cerca de {misses:0} em cada 10 vezes.";
    }
}

public static class ForecastArena
{
    public const int MinMatches = 100;
    public const double PaperEdge = 0.05;
    public static readonly TimeSpan ClosingWindow = TimeSpan.FromMinutes(90);
    private const double Z95 = 1.96;
    private const double Floor = 1e-6;

    public static ArenaStanding Evaluate(ForecasterKind forecaster, IReadOnlyList<(ForecastMatch Match, MatchForecast Forecast)> settled)
    {
        List<double> losses = [];
        List<double> gaps = [];
        List<double> returns = [];
        List<double> closing = [];
        int hits = 0;

        foreach ((ForecastMatch match, MatchForecast forecast) in settled)
        {
            int outcome = OutcomeOf(match);
            OutcomeProbabilities mine = new(forecast.Home, forecast.Draw, forecast.Away);
            OutcomeProbabilities market = FairOdds.FromOdds(forecast.HomeOdds, forecast.DrawOdds, forecast.AwayOdds)!;
            double loss = -Math.Log(Math.Max(mine[outcome], Floor));

            losses.Add(loss);
            gaps.Add(loss + Math.Log(Math.Max(market[outcome], Floor)));
            hits += mine.MostLikely == outcome ? 1 : 0;

            if (forecaster == ForecasterKind.Market || PaperBet(mine, forecast) is not { } pick)
            {
                continue;
            }

            double price = Price(forecast, pick);
            returns.Add(pick == outcome ? price - 1 : -1);

            if (Closing(match) is { } close)
            {
                closing.Add(price * close[pick] - 1);
            }
        }

        int count = settled.Count;
        double? gap = count > 0 && forecaster != ForecasterKind.Market ? gaps.Average() : null;
        double? margin = gap is null ? null : Margin(gaps);

        return new ArenaStanding(
            forecaster,
            count,
            count > 0 ? hits / (double)count : null,
            count > 0 ? losses.Average() : null,
            gap,
            margin,
            returns.Count,
            returns.Count > 0 ? returns.Average() : null,
            Margin(returns),
            closing.Count,
            closing.Count > 0 ? closing.Average() : null,
            Verdict(forecaster, count, gap, margin));
    }

    public static int? PaperBet(OutcomeProbabilities mine, MatchForecast forecast)
    {
        int best = Enumerable.Range(0, 3).MaxBy(i => mine[i] * Price(forecast, i));
        return mine[best] * Price(forecast, best) - 1 >= PaperEdge ? best : null;
    }

    public static int OutcomeOf(ForecastMatch match) => match.HomeGoals > match.AwayGoals ? 0 : match.HomeGoals == match.AwayGoals ? 1 : 2;

    public static OutcomeProbabilities? Closing(ForecastMatch match) =>
        match.OddsAt <= match.Start && match.Start - match.OddsAt <= ClosingWindow ? FairOdds.FromOdds(match.HomeOdds, match.DrawOdds, match.AwayOdds) : null;

    private static double Price(MatchForecast forecast, int outcome) => outcome switch { 0 => forecast.HomeOdds, 1 => forecast.DrawOdds, _ => forecast.AwayOdds };

    public static double? Margin(IReadOnlyList<double> values)
    {
        if (values.Count < 2)
        {
            return null;
        }

        double mean = values.Average();
        double variance = values.Sum(v => (v - mean) * (v - mean)) / (values.Count - 1);
        return Z95 * Math.Sqrt(variance / values.Count);
    }

    private static string Verdict(ForecasterKind forecaster, int count, double? gap, double? margin)
    {
        if (forecaster == ForecasterKind.Market)
        {
            return "É a referência a bater";
        }

        if (count < MinMatches)
        {
            return $"Cedo demais: {count} de {MinMatches} jogos";
        }

        if (gap + margin < 0)
        {
            return "Melhor do que o mercado";
        }

        return gap - margin > 0 ? "Pior do que o mercado" : "Sem diferença provada";
    }
}

public sealed record ListedMatch(OddsMatchDto Match, DateTimeOffset At)
{
    public static IReadOnlyList<ListedMatch> From(OddsSnapshot snapshot)
    {
        IEnumerable<ListedMatch> main = snapshot.Failure is null
            ? snapshot.Matches.Select(m => new ListedMatch(m, snapshot.FetchedAt))
            : snapshot.PlacardAt is { } pairedAt
                ? snapshot.Matches.Where(m => m.Placard is { Suspicious: false }).Select(m => new ListedMatch(WithPlacardOdds(m), pairedAt))
                : [];
        IEnumerable<ListedMatch> placard = snapshot.PlacardAt is { } at ? (snapshot.PlacardOnly ?? []).Select(m => new ListedMatch(m, at)) : [];

        return main.Concat(placard).ToList();
    }

    public IReadOnlyList<BookPrice> Prices(DateTimeOffset? placardAt)
    {
        BookPrice main = new(Match.Source, Match.HomeOdds, Match.DrawOdds, Match.AwayOdds, At);

        return Match.Source != PlacardParser.SourceName && Match.Placard is { Suspicious: false } quote && placardAt is { } at
            ? [main, new BookPrice(quote.Source, quote.HomeOdds, quote.DrawOdds, quote.AwayOdds, at)]
            : [main];
    }

    public bool IsSameMatch(ForecastMatch known) =>
        known.EventId == Match.Id
        || (known.Start - Match.Start).Duration() <= OddsMatcher.KickoffTolerance && OddsMatcher.SameTeam(known.Home, Match.Home) && OddsMatcher.SameTeam(known.Away, Match.Away);

    private static OddsMatchDto WithPlacardOdds(OddsMatchDto match) =>
        match with { Source = PlacardParser.SourceName, HomeOdds = match.Placard!.HomeOdds, DrawOdds = match.Placard.DrawOdds, AwayOdds = match.Placard.AwayOdds };
}

public static class FixtureMatcher
{
    public static FootballFixture? Find(ForecastMatch match, IEnumerable<FootballFixture> fixtures)
    {
        List<FootballFixture> candidates = fixtures
            .Where(f => (f.Start - match.Start).Duration() <= OddsMatcher.KickoffTolerance
                && SameTeam(match.Home, f.Home, f.HomeShort)
                && SameTeam(match.Away, f.Away, f.AwayShort))
            .Take(2)
            .ToList();

        return candidates.Count == 1 ? candidates[0] : null;
    }

    private static bool SameTeam(string name, string full, string shortName) => OddsMatcher.SameTeam(name, full) || OddsMatcher.SameTeam(name, shortName);
}
