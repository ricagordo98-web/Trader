using System.Text.Json;

namespace Trader.Core.Bets;

public enum StatKind
{
    Goals,
    Shots,
    OnTarget,
    Corners,
    Offsides,
    Fouls,
    Cards
}

public enum StatSide
{
    Match,
    Home,
    Away
}

public enum StatMatchStatus
{
    Scheduled,
    Finished,
    Cancelled,
    Other
}

public sealed class StatMatch
{
    public long Id { get; set; }
    public int LeagueId { get; set; }
    public int Season { get; set; }
    public DateTimeOffset Start { get; set; }
    public int HomeId { get; set; }
    public string Home { get; set; } = string.Empty;
    public int AwayId { get; set; }
    public string Away { get; set; } = string.Empty;
    public int? RefereeId { get; set; }
    public string? Referee { get; set; }
    public StatMatchStatus Status { get; set; }
    public bool RegularStage { get; set; } = true;
    public int? HomeGoals { get; set; }
    public int? AwayGoals { get; set; }
    public int? HomeShots { get; set; }
    public int? AwayShots { get; set; }
    public int? HomeOnTarget { get; set; }
    public int? AwayOnTarget { get; set; }
    public int? HomeCorners { get; set; }
    public int? AwayCorners { get; set; }
    public int? HomeOffsides { get; set; }
    public int? AwayOffsides { get; set; }
    public int? HomeFouls { get; set; }
    public int? AwayFouls { get; set; }
    public int? HomeCards { get; set; }
    public int? AwayCards { get; set; }
    public bool HasStats { get; set; }
    public int StatsTries { get; set; }
    public DateTimeOffset? StatsTriedAt { get; set; }

    public (int Home, int Away)? Value(StatKind kind)
    {
        (int? home, int? away) = kind switch
        {
            StatKind.Goals => (HomeGoals, AwayGoals),
            StatKind.Shots => (HomeShots, AwayShots),
            StatKind.OnTarget => (HomeOnTarget, AwayOnTarget),
            StatKind.Corners => (HomeCorners, AwayCorners),
            StatKind.Offsides => (HomeOffsides, AwayOffsides),
            StatKind.Fouls => (HomeFouls, AwayFouls),
            _ => (HomeCards, AwayCards)
        };

        return Status == StatMatchStatus.Finished && home is { } h && away is { } a ? (h, a) : null;
    }
}

public sealed class StatForecast
{
    public long Id { get; set; }
    public long MatchId { get; set; }
    public StatMatch Match { get; set; } = null!;
    public StatKind Kind { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string Model { get; set; } = string.Empty;
    public string Average { get; set; } = string.Empty;
}

public sealed class StatBet
{
    public long Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public long MatchId { get; set; }
    public StatMatch Match { get; set; } = null!;
    public StatKind Kind { get; set; }
    public StatSide Side { get; set; }
    public double Line { get; set; }
    public bool Over { get; set; }
    public double Price { get; set; }
    public double Probability { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed record StatExpectation(double Home, double Away, double AverageHome, double AverageAway);

public sealed record StatSettings(
    StatKind Kind,
    double HalfLifeDays,
    double Shrink,
    double RefereeShrink,
    double MatchDispersion,
    double TeamDispersion,
    IReadOnlyList<double> MatchLines,
    IReadOnlyList<double> TeamLines)
{
    // Picked on the Portuguese league up to 2021/22 and checked on the 1,365 matches after it.
    private static readonly Dictionary<StatKind, StatSettings> All = new StatSettings[]
    {
        new(StatKind.Goals, 900, 16, 0, 0, 0, [1.5, 2.5, 3.5], [0.5, 1.5, 2.5]),
        new(StatKind.Shots, 480, 4, 0, 0.01, 0.04, [21.5, 24.5, 27.5], [9.5, 12.5, 15.5]),
        new(StatKind.OnTarget, 480, 8, 0, 0, 0.01, [6.5, 8.5, 10.5], [2.5, 4.5, 6.5]),
        new(StatKind.Corners, 240, 16, 0, 0.02, 0.08, [7.5, 9.5, 11.5], [3.5, 5.5, 7.5]),
        new(StatKind.Offsides, 120, 8, 0, 0.08, 0.17, [2.5, 3.5, 4.5], [0.5, 1.5, 2.5]),
        new(StatKind.Fouls, 120, 8, 40, 0.01, 0.01, [24.5, 27.5, 30.5], [11.5, 13.5, 15.5]),
        new(StatKind.Cards, 120, 16, 40, 0.04, 0, [3.5, 4.5, 5.5], [1.5, 2.5, 3.5])
    }.ToDictionary(s => s.Kind);

    public static StatSettings For(StatKind kind) => All[kind];

    public bool UsesReferee => RefereeShrink > 0;
}

public static class StatOdds
{
    public const double MinLine = 0.5;
    public const double MaxLine = 60.5;
    public const double MinPrice = 1.01;
    public const double MaxPrice = 100;
    private const double MinProbability = 0.001;
    private const int LineCount = 5;
    private const double WideStepFrom = 15;

    // Negative binomial: like Poisson, but with room for the extra spread seen in real matches.
    public static double Over(double line, double mean, double dispersion)
    {
        int last = (int)Math.Floor(line);
        double under = 0;
        double current = dispersion < 1e-6 ? Math.Exp(-mean) : Math.Pow(1 + dispersion * mean, -1 / dispersion);

        for (int n = 0; n <= last; n++)
        {
            under += current;
            current *= dispersion < 1e-6 ? mean / (n + 1) : (n + 1 / dispersion) / (n + 1) * (dispersion * mean / (1 + dispersion * mean));
        }

        return Math.Clamp(1 - under, MinProbability, 1 - MinProbability);
    }

    public static double Over(StatKind kind, StatSide side, StatExpectation expected, double line)
    {
        StatSettings settings = StatSettings.For(kind);
        return Over(line, Mean(side, expected), side == StatSide.Match ? settings.MatchDispersion : settings.TeamDispersion);
    }

    public static double Mean(StatSide side, StatExpectation expected) => side switch
    {
        StatSide.Match => expected.Home + expected.Away,
        StatSide.Home => expected.Home,
        _ => expected.Away
    };

    public static IReadOnlyList<double> Lines(double mean)
    {
        int step = mean >= WideStepFrom ? 2 : 1;
        double first = Math.Max(MinLine, Math.Round(mean) - 0.5 - step * (LineCount / 2));
        return Enumerable.Range(0, LineCount).Select(i => first + i * step).ToList();
    }

    public static string? Validate(SaveStatBetRequest request)
    {
        if (!Enum.IsDefined(request.Kind) || !Enum.IsDefined(request.Side))
        {
            return "Escolhe a estatística e a equipa.";
        }

        if (!double.IsFinite(request.Line) || request.Line is < MinLine or > MaxLine || request.Line % 1 != 0.5)
        {
            return "A linha tem de acabar em ,5 (por exemplo 9,5).";
        }

        return double.IsFinite(request.Price) && request.Price is >= MinPrice and <= MaxPrice ? null : "Indica uma odd entre 1,01 e 100.";
    }
}

public static class StatScore
{
    public static double[] Probabilities(StatKind kind, StatExpectation expected)
    {
        StatSettings settings = StatSettings.For(kind);

        return
        [
            .. settings.MatchLines.Select(l => StatOdds.Over(kind, StatSide.Match, expected, l)),
            .. settings.TeamLines.Select(l => StatOdds.Over(kind, StatSide.Home, expected, l)),
            .. settings.TeamLines.Select(l => StatOdds.Over(kind, StatSide.Away, expected, l))
        ];
    }

    public static bool[] Hits(StatKind kind, (int Home, int Away) value)
    {
        StatSettings settings = StatSettings.For(kind);

        return
        [
            .. settings.MatchLines.Select(l => value.Home + value.Away > l),
            .. settings.TeamLines.Select(l => value.Home > l),
            .. settings.TeamLines.Select(l => value.Away > l)
        ];
    }

    public static StatSample Compare(StatKind kind, IReadOnlyList<double> model, IReadOnlyList<double> average, (int Home, int Away) value)
    {
        bool[] hits = Hits(kind, value);
        int matchLines = StatSettings.For(kind).MatchLines.Count;
        double[] own = Losses(model, hits);
        double[] other = Losses(average, hits);

        return new StatSample(
            other.Take(matchLines).Average(), other.Take(matchLines).Average() - own.Take(matchLines).Average(),
            other.Skip(matchLines).Average(), other.Skip(matchLines).Average() - own.Skip(matchLines).Average());
    }

    public static StatCheck Summarise(IReadOnlyList<StatSample> samples) => samples.Count == 0
        ? new StatCheck(0, 0, null, 0, null)
        : new StatCheck(
            samples.Count,
            samples.Average(s => s.MatchGain) / samples.Average(s => s.MatchLoss),
            ForecastArena.Margin(samples.Select(s => s.MatchGain).ToList()) / samples.Average(s => s.MatchLoss),
            samples.Average(s => s.TeamGain) / samples.Average(s => s.TeamLoss),
            ForecastArena.Margin(samples.Select(s => s.TeamGain).ToList()) / samples.Average(s => s.TeamLoss));

    private static double[] Losses(IReadOnlyList<double> probabilities, bool[] hits) =>
        hits.Select((hit, i) => -Math.Log(hit ? probabilities[i] : 1 - probabilities[i])).ToArray();
}

public sealed record StatSample(double MatchLoss, double MatchGain, double TeamLoss, double TeamGain);

// Gains are the share of the league average's error that the model removes.
public sealed record StatCheck(int Matches, double MatchGain, double? MatchMargin, double TeamGain, double? TeamMargin)
{
    public const int MinMatches = 300;

    public bool MatchProven => Matches >= MinMatches && MatchGain - MatchMargin > 0;

    public bool TeamProven => Matches >= MinMatches && TeamGain - TeamMargin > 0;
}

public sealed class StatModel
{
    public const int MinTeamMatches = 5;
    private const int MinLeagueMatches = 50;
    private const double LeagueHalfLife = 365;
    private const double RefereeHalfLife = 1000;

    private readonly StatSettings _settings;
    private readonly Dictionary<int, Strength> _attack = [];
    private readonly Dictionary<int, Strength> _defence = [];
    private readonly Dictionary<int, Strength> _referees = [];
    private readonly Dictionary<int, int> _played = [];
    private readonly List<StatSample> _samples = [];
    private readonly double[] _hits;
    private double _home;
    private double _away;
    private double _weight;
    private double _at;
    private int _matches;

    private StatModel(StatKind kind)
    {
        _settings = StatSettings.For(kind);
        _hits = new double[_settings.MatchLines.Count + 2 * _settings.TeamLines.Count];
    }

    public StatCheck Check { get; private set; } = StatScore.Summarise([]);

    public StatCalibration Calibration { get; } = new();

    // Every match is predicted from earlier ones only, then learned. That is what makes Check an honest test.
    public static StatModel Build(StatKind kind, IEnumerable<StatMatch> matches)
    {
        StatModel model = new(kind);
        List<StatMatch> played = matches.Where(m => m.RegularStage && m.Value(kind) is not null).OrderBy(m => m.Start).ThenBy(m => m.Id).ToList();
        int firstTested = played.Count == 0 ? 0 : played.Min(m => m.Season) + 1;

        foreach (StatMatch match in played)
        {
            (int Home, int Away) value = match.Value(kind)!.Value;

            if (match.Season >= firstTested && model.Expect(match.HomeId, match.AwayId, match.RefereeId, match.Start) is { } expected)
            {
                double[] probabilities = StatScore.Probabilities(kind, expected);
                bool[] hits = StatScore.Hits(kind, value);
                model._samples.Add(StatScore.Compare(kind, probabilities, model.Averages(), value));

                for (int i = 0; i < hits.Length; i++)
                {
                    model.Calibration.Add(probabilities[i], hits[i]);
                }
            }

            model.Learn(match, value);
        }

        model.Check = StatScore.Summarise(model._samples);
        return model;
    }

    public StatExpectation? Expect(int homeId, int awayId, int? refereeId, DateTimeOffset at)
    {
        if (_matches < MinLeagueMatches || Math.Min(_played.GetValueOrDefault(homeId), _played.GetValueOrDefault(awayId)) < MinTeamMatches)
        {
            return null;
        }

        double day = Day(at);
        (double home, double away, _, _, _, _) = Raw(homeId, awayId, day);
        double referee = _settings.UsesReferee && refereeId is { } id && _referees.TryGetValue(id, out Strength? strength)
            ? strength.Ratio(day, RefereeHalfLife, _settings.RefereeShrink, (_home + _away) / _weight)
            : 1;

        return new StatExpectation(home * referee, away * referee, _home / _weight, _away / _weight);
    }

    public double[] Averages() => _hits.Select(h => (h + 1) / (_weight + 2)).ToArray();

    private (double Home, double Away, double HomeAttack, double HomeDefence, double AwayAttack, double AwayDefence) Raw(int homeId, int awayId, double day)
    {
        double mean = (_home + _away) / (2 * _weight);
        double homeAttack = Ratio(_attack, homeId, day, mean);
        double homeDefence = Ratio(_defence, homeId, day, mean);
        double awayAttack = Ratio(_attack, awayId, day, mean);
        double awayDefence = Ratio(_defence, awayId, day, mean);
        return (_home / _weight * homeAttack * awayDefence, _away / _weight * awayAttack * homeDefence, homeAttack, homeDefence, awayAttack, awayDefence);
    }

    private double Ratio(Dictionary<int, Strength> source, int id, double day, double mean) =>
        source.TryGetValue(id, out Strength? strength) ? strength.Ratio(day, _settings.HalfLifeDays, _settings.Shrink, mean) : 1;

    private void Learn(StatMatch match, (int Home, int Away) value)
    {
        double day = Day(match.Start);
        double fade = _matches == 0 ? 1 : Math.Pow(0.5, (day - _at) / LeagueHalfLife);
        _home *= fade;
        _away *= fade;
        _weight *= fade;
        _at = day;

        if (_matches >= MinLeagueMatches)
        {
            (double home, double away, double homeAttack, double homeDefence, double awayAttack, double awayDefence) = Raw(match.HomeId, match.AwayId, day);
            double homeMean = _home / _weight;
            double awayMean = _away / _weight;
            Get(_attack, match.HomeId).Add(day, _settings.HalfLifeDays, value.Home, homeMean * awayDefence);
            Get(_defence, match.AwayId).Add(day, _settings.HalfLifeDays, value.Home, homeMean * homeAttack);
            Get(_attack, match.AwayId).Add(day, _settings.HalfLifeDays, value.Away, awayMean * homeDefence);
            Get(_defence, match.HomeId).Add(day, _settings.HalfLifeDays, value.Away, awayMean * awayAttack);

            if (match.RefereeId is { } referee)
            {
                Get(_referees, referee).Add(day, RefereeHalfLife, value.Home + value.Away, home + away);
            }

            _played[match.HomeId] = _played.GetValueOrDefault(match.HomeId) + 1;
            _played[match.AwayId] = _played.GetValueOrDefault(match.AwayId) + 1;
        }

        bool[] hits = StatScore.Hits(_settings.Kind, value);

        for (int i = 0; i < _hits.Length; i++)
        {
            _hits[i] = _hits[i] * fade + (hits[i] ? 1 : 0);
        }

        _home += value.Home;
        _away += value.Away;
        _weight++;
        _matches++;
    }

    private static Strength Get(Dictionary<int, Strength> source, int id)
    {
        if (!source.TryGetValue(id, out Strength? strength))
        {
            strength = new Strength();
            source[id] = strength;
        }

        return strength;
    }

    private static double Day(DateTimeOffset at) => at.UtcTicks / (double)TimeSpan.TicksPerDay;

    private sealed class Strength
    {
        private double _actual;
        private double _expected;
        private double _day;

        // Pulled towards 1 (an average team) as if it had already played `shrink` average matches.
        public double Ratio(double day, double halfLife, double shrink, double mean)
        {
            double fade = Math.Pow(0.5, (day - _day) / halfLife);
            return (_actual * fade + shrink * mean) / (_expected * fade + shrink * mean);
        }

        public void Add(double day, double halfLife, double actual, double expected)
        {
            double fade = Math.Pow(0.5, (day - _day) / halfLife);
            _actual = _actual * fade + actual;
            _expected = _expected * fade + expected;
            _day = day;
        }
    }
}

public sealed class StatLeague
{
    private const int RecentCount = 10;

    private readonly IReadOnlyList<StatMatch> _played;
    private readonly Dictionary<StatKind, StatModel> _models;

    public StatLeague(int id, IReadOnlyList<StatMatch> matches)
    {
        Id = id;
        _played = matches.Where(m => m.Status == StatMatchStatus.Finished && m.HasStats).OrderByDescending(m => m.Start).ToList();
        _models = Enum.GetValues<StatKind>().ToDictionary(k => k, k => StatModel.Build(k, _played));
    }

    public int Id { get; }

    public bool Ready => _models[StatKind.Goals].Check.Matches >= StatCheck.MinMatches;

    public StatCheck Check(StatKind kind) => _models[kind].Check;

    public StatCalibration Calibration(StatKind kind) => _models[kind].Calibration;

    public double[] Averages(StatKind kind) => _models[kind].Averages();

    public StatExpectation? Expect(StatKind kind, StatMatch match) => _models[kind].Expect(match.HomeId, match.AwayId, match.RefereeId, match.Start);

    public StatMarketDto? Market(StatKind kind, StatMatch match)
    {
        if (Expect(kind, match) is not { } expected)
        {
            return null;
        }

        StatCheck check = Check(kind);

        return new StatMarketDto(
            kind, expected, check.MatchProven, check.TeamProven,
            Form(kind, match.HomeId, true, match.Start), Form(kind, match.AwayId, false, match.Start),
            StatSettings.For(kind).UsesReferee ? RefereeAverage(kind, match) : null);
    }

    private TeamStatForm Form(StatKind kind, int team, bool atHome, DateTimeOffset before)
    {
        List<(bool Home, int For, int Against)> all = _played
            .Where(m => m.Start < before && (m.HomeId == team || m.AwayId == team) && m.Value(kind) is not null)
            .Select(m => m.HomeId == team ? (true, m.Value(kind)!.Value.Home, m.Value(kind)!.Value.Away) : (false, m.Value(kind)!.Value.Away, m.Value(kind)!.Value.Home))
            .ToList();
        List<(bool Home, int For, int Against)> venue = all.Where(m => m.Home == atHome).Take(RecentCount).ToList();
        List<(bool Home, int For, int Against)> recent = all.Take(RecentCount).ToList();

        return new TeamStatForm(
            Average(recent, m => m.For), Average(recent, m => m.Against),
            Average(venue, m => m.For), Average(venue, m => m.Against),
            recent.Select(m => m.For).ToList());
    }

    private RefereeStat? RefereeAverage(StatKind kind, StatMatch match)
    {
        List<int> values = match.RefereeId is { } referee
            ? _played.Where(m => m.Start < match.Start && m.RefereeId == referee && m.Value(kind) is not null).Select(m => m.Value(kind)!.Value.Home + m.Value(kind)!.Value.Away).ToList()
            : [];
        return values.Count == 0 ? null : new RefereeStat(values.Average(), values.Count);
    }

    private static double? Average(IReadOnlyList<(bool Home, int For, int Against)> matches, Func<(bool Home, int For, int Against), int> value) =>
        matches.Count == 0 ? null : matches.Average(value);
}

public sealed record TeamStatForm(double? For, double? Against, double? VenueFor, double? VenueAgainst, IReadOnlyList<int> Recent);

public sealed record RefereeStat(double Average, int Matches);

public sealed record StatMarketDto(StatKind Kind, StatExpectation Expected, bool MatchProven, bool TeamProven, TeamStatForm Home, TeamStatForm Away, RefereeStat? Referee);

public sealed record StatHeadline(StatKind Kind, double Expected, double Line, double Over);

public sealed record StatMatchSummary(long Id, string League, string Home, string Away, DateTimeOffset Start, IReadOnlyList<StatHeadline> Headlines);

public sealed record StatStanding(StatKind Kind, StatCheck History, StatCheck Live, int Bets, double? Return, double? ReturnMargin);

public sealed record StatLeagueDto(string Name, bool Ready, int Loaded, int Total, IReadOnlyList<StatStanding> Standings);

public sealed record StatBetDto(long Id, long MatchId, string Home, string Away, DateTimeOffset Start, StatKind Kind, StatSide Side, double Line, bool Over, double Price, double Probability, int? Result, bool? Won, bool Voided);

public sealed record StatOverview(bool Configured, string? Note, IReadOnlyList<StatMatchSummary> Upcoming, IReadOnlyList<StatLeagueDto> Leagues, IReadOnlyList<StatBetDto> Bets, IReadOnlyList<StatFinishedMatch> Finished, IReadOnlyList<StatCalibrationBand> HistoryCalibration, IReadOnlyList<StatCalibrationBand> LiveCalibration);

public sealed record StatMatchDetail(long Id, string League, string Home, string Away, DateTimeOffset Start, bool Open, string? Referee, IReadOnlyList<StatMarketDto> Markets, IReadOnlyList<StatBetDto> Bets, bool HasForecast, IReadOnlyList<StatMarketResult> Results);

public sealed record SaveStatBetRequest(StatKind Kind, StatSide Side, double Line, bool Over, double Price);

public static class StatLinks
{
    // The two sources spell some clubs very differently, so one matching team is enough when only one match fits the kickoff.
    public static StatMatchSummary? Find(MatchForecastDto match, IEnumerable<StatMatchSummary> known)
    {
        List<StatMatchSummary> candidates = known.Where(k => (k.Start - match.Start).Duration() <= OddsMatcher.KickoffTolerance).ToList();
        List<StatMatchSummary> both = candidates.Where(k => OddsMatcher.SameTeam(k.Home, match.Home) && OddsMatcher.SameTeam(k.Away, match.Away)).ToList();

        if (both.Count > 0)
        {
            return both.Count == 1 ? both[0] : null;
        }

        List<StatMatchSummary> either = candidates.Where(k => OddsMatcher.SameTeam(k.Home, match.Home) || OddsMatcher.SameTeam(k.Away, match.Away)).ToList();
        return either.Count == 1 ? either[0] : null;
    }
}

public sealed record StatSeason(int Id, int Year);

public static class MatchStatsParser
{
    private static readonly string[] RegularStages = ["regular-season", "league-phase"];

    public static IReadOnlyList<StatSeason> Seasons(JsonElement root) =>
        root.GetProperty("seasons").EnumerateArray().Select(s => new StatSeason(s.GetProperty("id").GetInt32(), s.GetProperty("year").GetInt32())).ToList();

    public static IReadOnlyList<StatMatch> Matches(JsonElement root, int leagueId, int season) =>
        root.GetProperty("results").EnumerateArray().Select(e => Match(e, leagueId, season)).OfType<StatMatch>().ToList();

    // Returns false when the source has no statistics for the match yet.
    public static bool ApplyStats(StatMatch match, JsonElement root)
    {
        if (!root.TryGetProperty("stats", out JsonElement stats) || stats.ValueKind != JsonValueKind.Object
            || !stats.TryGetProperty("home", out JsonElement home) || home.ValueKind != JsonValueKind.Object
            || !stats.TryGetProperty("away", out JsonElement away) || away.ValueKind != JsonValueKind.Object
            || Number(home, "total_shots") is not { } homeShots || Number(away, "total_shots") is not { } awayShots)
        {
            return false;
        }

        match.HomeShots = homeShots;
        match.AwayShots = awayShots;
        match.HomeOnTarget = Number(home, "shots_on_target");
        match.AwayOnTarget = Number(away, "shots_on_target");
        match.HomeCorners = Number(home, "corner_kicks");
        match.AwayCorners = Number(away, "corner_kicks");
        match.HomeFouls = Number(home, "fouls");
        match.AwayFouls = Number(away, "fouls");
        match.HomeCards = Number(home, "yellow_cards") + (Number(home, "red_cards") ?? 0);
        match.AwayCards = Number(away, "yellow_cards") + (Number(away, "red_cards") ?? 0);
        match.HomeOffsides = Number(home, "offsides");
        match.AwayOffsides = Number(away, "offsides");

        // The source leaves offsides out of matches that had none.
        if (match.HomeOffsides is null && match.AwayOffsides is null)
        {
            match.HomeOffsides = 0;
            match.AwayOffsides = 0;
        }

        // No real match ends without a single foul: these are gaps in the source.
        if (match.HomeFouls == 0 && match.AwayFouls == 0)
        {
            match.HomeFouls = null;
            match.AwayFouls = null;
        }

        match.HasStats = true;
        return true;
    }

    private static StatMatch? Match(JsonElement e, int leagueId, int season)
    {
        if (!e.TryGetProperty("id", out JsonElement id) || !id.TryGetInt64(out long eventId)
            || Number(e, "home_team_id") is not { } homeId || Number(e, "away_team_id") is not { } awayId
            || Text(e, "home_team") is not { } home || Text(e, "away_team") is not { } away
            || Text(e, "event_date") is not { } date || !DateTimeOffset.TryParse(date, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out DateTimeOffset start))
        {
            return null;
        }

        bool replaced = e.TryGetProperty("replaced_by", out JsonElement other) && other.ValueKind != JsonValueKind.Null;
        bool extraTime = e.TryGetProperty("extra_time_score", out JsonElement extra) && extra.ValueKind != JsonValueKind.Null;

        return new StatMatch
        {
            Id = eventId,
            LeagueId = leagueId,
            Season = season,
            Start = start,
            HomeId = homeId,
            Home = home,
            AwayId = awayId,
            Away = away,
            RefereeId = Number(e, "referee_id"),
            Status = replaced ? StatMatchStatus.Cancelled : Text(e, "status") switch
            {
                "notstarted" or "upcoming" => StatMatchStatus.Scheduled,
                "finished" => StatMatchStatus.Finished,
                "cancelled" => StatMatchStatus.Cancelled,
                _ => StatMatchStatus.Other
            },
            RegularStage = !extraTime && (Text(e, "stage") is not { Length: > 0 } stage || RegularStages.Contains(stage)),
            HomeGoals = Number(e, "home_score"),
            AwayGoals = Number(e, "away_score")
        };
    }

    private static int? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : null;

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
