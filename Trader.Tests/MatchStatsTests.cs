using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Trader.Core.Bets;
using Trader.Infrastructure.Bets;
using Trader.Infrastructure.Persistence;

namespace Trader.Tests;

public class MatchStatsModelTests
{
    [Theory]
    [InlineData(2.5, 0)]
    [InlineData(5, 0.08)]
    [InlineData(25, 0.01)]
    public void Over_AddsUpToTheRequestedMean(double mean, double dispersion) =>
        Enumerable.Range(0, 60).Sum(n => StatOdds.Over(n + 0.5, mean, dispersion)).Should().BeApproximately(mean, 0.06);
    [Fact]
    public void Over_MatchesTheKnownPoissonValue() =>
        StatOdds.Over(2.5, 2.5, 0).Should().BeApproximately(0.456187, 1e-6);

    [Fact]
    public void Model_LearnsWhichTeamTakesMoreCorners_AndProvesItOnLaterSeasons()
    {
        StatLeague league = new(2, StatSamples.League(4));
        StatMatch next = StatSamples.Match(9999, 2026, 200, 1, 2);

        StatExpectation expected = league.Expect(StatKind.Corners, next)!;

        expected.Home.Should().BeGreaterThan(expected.Away * 1.5);
        league.Ready.Should().BeTrue();
        league.Check(StatKind.Corners).TeamProven.Should().BeTrue();
        league.Market(StatKind.Corners, next)!.Home.Recent.Should().HaveCount(10);
    }

    [Fact]
    public void Model_WhenAllTeamsAreEqual_IsNotProven()
    {
        Random random = new(5);
        List<StatMatch> matches = StatSamples.League(4);

        foreach (StatMatch match in matches)
        {
            match.HomeCorners = random.Next(2, 9);
            match.AwayCorners = random.Next(2, 9);
        }

        new StatLeague(2, matches).Check(StatKind.Corners).TeamProven.Should().BeFalse();
    }

    [Fact]
    public void Model_NeverUsesTheMatchItIsPredicting()
    {
        List<StatMatch> matches = StatSamples.League(3);
        StatCheck before = StatModel.Build(StatKind.Corners, matches.SkipLast(1)).Check;
        matches[^1].HomeCorners = 60;
        StatModel changed = StatModel.Build(StatKind.Corners, matches);

        changed.Check.Matches.Should().Be(before.Matches + 1);
        changed.Expect(1, 2, null, matches[^1].Start.AddMinutes(-1)).Should().NotBeNull();
    }

    [Fact]
    public void Model_AbstainsOnTeamsWithoutHistory() =>
        new StatLeague(2, StatSamples.League(2)).Expect(StatKind.Corners, StatSamples.Match(9999, 2026, 200, 1, 77)).Should().BeNull();

    [Fact]
    public void Parser_ReadsMatches_AndKeepsPlayoffsOutOfTheModel()
    {
        IReadOnlyList<StatMatch> matches = MatchStatsParser.Matches(JsonDocument.Parse(StatSamples.Events).RootElement, 2, 2026);

        matches.Should().HaveCount(4);
        matches[0].Status.Should().Be(StatMatchStatus.Finished);
        matches[0].RegularStage.Should().BeTrue();
        matches[1].Status.Should().Be(StatMatchStatus.Scheduled);
        matches[2].RegularStage.Should().BeFalse();
        matches[3].Status.Should().Be(StatMatchStatus.Cancelled);
    }

    [Fact]
    public void Parser_MissingOffsidesMeanNone_ButZeroFoulsMeanNoData()
    {
        StatMatch match = new() { Status = StatMatchStatus.Finished };

        MatchStatsParser.ApplyStats(match, JsonDocument.Parse(StatSamples.Stats(0)).RootElement).Should().BeTrue();

        match.Value(StatKind.Offsides).Should().Be((0, 0));
        match.Value(StatKind.Fouls).Should().BeNull();
        match.Value(StatKind.Cards).Should().Be((3, 1));
        MatchStatsParser.ApplyStats(new StatMatch(), JsonDocument.Parse("""{"stats":null}""").RootElement).Should().BeFalse();
    }

    [Fact]
    public void Calibration_CountsTheSideTheModelPreferred()
    {
        StatCalibration calibration = new();
        calibration.Add(0.72, true);
        calibration.Add(0.28, false);
        calibration.Add(0.28, true);

        StatCalibrationBand band = calibration.ToBands().Should().ContainSingle().Subject;

        band.Lines.Should().Be(3);
        band.Predicted.Should().BeApproximately(0.72, 1e-9);
        band.Actual.Should().BeApproximately(2 / 3.0, 1e-9);
    }

    [Theory]
    [InlineData(0.5, 1.9, true, StatVerdict.Bad)]
    [InlineData(0.5, 2.04, true, StatVerdict.Thin)]
    [InlineData(0.5, 2.2, true, StatVerdict.Value)]
    [InlineData(0.5, 2.2, false, StatVerdict.Unproven)]
    [InlineData(0.5, 3, true, StatVerdict.Suspicious)]
    public void Verdict_IsCautious(double probability, double price, bool proven, StatVerdict expected) =>
        StatText.Verdict(probability, price, proven).Should().Be(expected);

    [Fact]
    public void Links_AcceptOneMatchingTeam_OnlyWhenASingleMatchFits()
    {
        DateTimeOffset start = new(2026, 12, 28, 18, 0, 0, TimeSpan.Zero);
        MatchForecastDto listed = new(1, "Placard", "Liga", "Maritimo", "SC Braga", start, 5, 3.6, 1.6, new OutcomeProbabilities(0.2, 0.2, 0.6), null!, null, null, null, "");
        StatMatchSummary match = new(7, "Liga Portugal", "CS Marítimo", "Sporting Braga", start, []);

        StatLinks.Find(listed, [match, match with { Id = 8, Home = "Gil Vicente", Away = "FC Arouca" }])!.Id.Should().Be(7);
        StatLinks.Find(listed, [match with { Start = start.AddHours(3) }]).Should().BeNull();
    }
}

public sealed class MatchStatsServiceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly ServiceProvider _provider;
    private readonly FeedHandler _handler = new();
    private readonly MatchStatsFeed _feed;
    private readonly FakeTime _time = new() { Now = Now };

    public MatchStatsServiceTests()
    {
        _connection.Open();
        _provider = new ServiceCollection().AddDbContext<TraderDbContext>(o => o.UseSqlite(_connection)).BuildServiceProvider();
        using TraderDbContext db = Context();
        db.Database.EnsureCreated();
        IHttpClientFactory factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(_handler, false) { BaseAddress = new Uri("https://example.test/") });
        _feed = new MatchStatsFeed(factory, _provider.GetRequiredService<IServiceScopeFactory>(), Options.Create(new MatchStatsOptions { ApiKey = "key", RequestSpacing = TimeSpan.Zero, HistorySeasons = 0 }), _time, NullLogger<MatchStatsFeed>.Instance);
    }

    [Fact]
    public async Task Bet_IsPricedByTheServer_LocksAtKickoff_AndSettlesItself()
    {
        await SeedAsync();
        MatchStatsService service = Service();

        (await service.SaveBetAsync("me", 9999, new SaveStatBetRequest(StatKind.Corners, StatSide.Home, 5.5, true, 1.9), default)).Should().BeNull();
        (await service.SaveBetAsync("me", 9999, new SaveStatBetRequest(StatKind.Corners, StatSide.Home, 5.5, true, 2.1), default)).Should().NotBeNull();
        (await service.SaveBetAsync("me", 9999, new SaveStatBetRequest(StatKind.Corners, StatSide.Home, 5, true, 1.9), default)).Should().NotBeNull();
        await service.StoreForecastsAsync(default);

        (await service.GetMatchAsync("other", 9999, default))!.Bets.Should().BeEmpty();
        StatBetDto bet = (await service.GetMatchAsync("me", 9999, default))!.Bets.Should().ContainSingle().Subject;
        bet.Probability.Should().BeGreaterThan(0.5);

        _time.Now = Now.AddHours(5);
        (await Service().SaveBetAsync("me", 9999, new SaveStatBetRequest(StatKind.Corners, StatSide.Match, 9.5, true, 1.9), default)).Should().Contain("começou");
        (await Service().DeleteBetAsync("me", bet.Id, default)).Should().Contain("começou");

        await using (TraderDbContext db = Context())
        {
            StatMatch match = await db.StatMatches.SingleAsync(m => m.Id == 9999);
            match.Status = StatMatchStatus.Finished;
            match.HomeCorners = 8;
            match.AwayCorners = 2;
            await db.SaveChangesAsync();
        }

        (await Service().GetMatchAsync("me", 9999, default))!.Results.Should().BeEmpty();
        (await Service().GetAsync("me", default)).Finished.Should().ContainSingle(m => m.Lines == 0);

        await using (TraderDbContext db = Context())
        {
            (await db.StatMatches.SingleAsync(m => m.Id == 9999)).HasStats = true;
            await db.SaveChangesAsync();
        }

        StatMatchDetail detail = (await Service().GetMatchAsync("me", 9999, default))!;
        detail.Open.Should().BeFalse();
        StatMarketResult result = detail.Results.Should().ContainSingle(r => r.Kind == StatKind.Corners).Subject;
        result.Lines.Should().HaveCount(9);
        result.Lines.Single(l => l.Side == StatSide.Home && l.Line == 7.5).Happened.Should().BeTrue();
        result.Lines.Single(l => l.Side == StatSide.Away && l.Line == 3.5).Happened.Should().BeFalse();

        StatOverview overview = await Service().GetAsync("me", default);
        overview.Finished.Should().ContainSingle(m => m.Lines == 9 && m.ExpectedRight > 4.5);
        overview.LiveCalibration.Sum(b => b.Lines).Should().Be(9);
        overview.HistoryCalibration.Should().NotBeEmpty();
        overview.Bets.Should().ContainSingle(b => b.Won == true && b.Result == 8);
        StatStanding corners = overview.Leagues[0].Standings.Single(s => s.Kind == StatKind.Corners);
        corners.Live.Matches.Should().Be(1);
        corners.Return.Should().BeApproximately(0.9, 1e-9);
    }

    [Fact]
    public async Task Overview_ListsUpcomingMatchesOnlyForReadyLeagues()
    {
        await SeedAsync();
        await using (TraderDbContext db = Context())
        {
            StatMatch other = StatSamples.Match(8888, 2026, 0, 1, 2);
            other.LeagueId = 1;
            other.Start = Now.AddHours(4);
            db.StatMatches.Add(other);
            await db.SaveChangesAsync();
        }

        StatOverview overview = await Service().GetAsync("me", default);

        overview.Upcoming.Should().ContainSingle(m => m.Id == 9999).Which.Headlines.Should().Contain(h => h.Kind == StatKind.Corners);
        overview.Leagues.Single(l => l.Name == "Premier League").Ready.Should().BeFalse();
    }

    [Fact]
    public async Task Feed_StoresMatchesAndStatistics_WithoutRepeatingWork()
    {
        await _feed.RefreshAsync(default);
        int calls = _handler.Urls.Count;
        await _feed.RefreshAsync(default);

        await using TraderDbContext db = Context();
        StatMatch match = await db.StatMatches.SingleAsync(m => m.Id == 1);
        match.HasStats.Should().BeTrue();
        match.HomeCorners.Should().Be(7);
        (await db.StatMatches.SingleAsync(m => m.Id == 2)).Referee.Should().Be("Ref");
        _handler.Urls.Should().HaveCount(calls);
        _handler.Keys.Should().OnlyContain(k => k == "Token key");
        _feed.Note.Should().BeNull();
    }

    [Fact]
    public async Task Feed_NearTheDailyLimit_StopsReadingHistory()
    {
        _handler.Left = 100;

        await _feed.RefreshAsync(default);

        _handler.Urls.Should().NotContain(u => u.Contains("/stats/"));
        _feed.Note.Should().Contain("amanhã");
    }

    [Fact]
    public async Task Feed_WhenLimited_WaitsAsLongAsAsked()
    {
        _handler.Limited = true;
        await _feed.RefreshAsync(default);
        int calls = _handler.Urls.Count;
        _time.Now = Now.AddMinutes(30);
        await _feed.RefreshAsync(default);
        _handler.Urls.Should().HaveCount(calls);

        _time.Now = Now.AddHours(3);
        await _feed.RefreshAsync(default);
        _handler.Urls.Count.Should().BeGreaterThan(calls);
    }

    public void Dispose()
    {
        _feed.Dispose();
        _provider.Dispose();
        _connection.Dispose();
    }

    private async Task SeedAsync()
    {
        await using TraderDbContext db = Context();
        db.StatMatches.AddRange(StatSamples.League(4));
        StatMatch next = StatSamples.Match(9999, 2026, 0, 1, 2);
        next.Start = Now.AddHours(4);
        db.StatMatches.Add(next);
        await db.SaveChangesAsync();
    }

    private MatchStatsService Service() => new(Context(), _feed, _time);

    private TraderDbContext Context() => new(new DbContextOptionsBuilder<TraderDbContext>().UseSqlite(_connection).Options);

    private sealed class FakeTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FeedHandler : HttpMessageHandler
    {
        public List<string> Urls { get; } = [];

        public List<string> Keys { get; } = [];

        public int Left { get; set; } = 7000;

        public bool Limited { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri!.ToString();
            Urls.Add(url);
            Keys.Add(string.Join(' ', request.Headers.GetValues("Authorization")));

            if (Limited)
            {
                HttpResponseMessage limited = new(HttpStatusCode.TooManyRequests);
                limited.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromHours(2));
                return Task.FromResult(limited);
            }

            string json = url switch
            {
                _ when url.Contains("leagues/2/seasons") => """{"seasons":[{"id":10,"year":2026},{"id":9,"year":2025}]}""",
                _ when url.Contains("/seasons") => """{"seasons":[]}""",
                _ when url.Contains("/stats/") => StatSamples.Stats(12),
                _ when url.Contains("referees/") => """{"id":5,"name":"Ref"}""",
                _ => StatSamples.Events
            };
            HttpResponseMessage response = new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            response.Headers.TryAddWithoutValidation("ratelimit", $"\"football\";r={Left};t=100");
            return Task.FromResult(response);
        }
    }
}

public static class StatSamples
{
    private const int Teams = 16;
    private static readonly DateTimeOffset FirstSeason = new(2023, 8, 1, 18, 0, 0, TimeSpan.Zero);

    public const string Events = """
        {"count":4,"next":null,"results":[
          {"id":1,"home_team_id":1,"home_team":"A","away_team_id":2,"away_team":"B","referee_id":5,"event_date":"2026-12-20T18:00:00+00:00","status":"finished","stage":"regular-season","home_score":2,"away_score":1,"extra_time_score":null,"replaced_by":null},
          {"id":2,"home_team_id":1,"home_team":"A","away_team_id":2,"away_team":"B","referee_id":5,"event_date":"2026-12-26T18:00:00+00:00","status":"notstarted","stage":"regular-season","home_score":null,"away_score":null,"extra_time_score":null,"replaced_by":null},
          {"id":3,"home_team_id":1,"home_team":"A","away_team_id":2,"away_team":"B","referee_id":null,"event_date":"2027-05-28T18:00:00+00:00","status":"notstarted","stage":"final","home_score":null,"away_score":null},
          {"id":4,"home_team_id":1,"home_team":"A","away_team_id":2,"away_team":"B","event_date":"2026-12-27T18:00:00+00:00","status":"notstarted","stage":"regular-season","replaced_by":9},
          {"id":5,"home_team":"broken"}
        ]}
        """;

    public static string Stats(int fouls) =>
        $$$"""{"stats":{"home":{"total_shots":14,"shots_on_target":5,"corner_kicks":7,"fouls":{{{fouls}}},"yellow_cards":2,"red_cards":1},"away":{"total_shots":9,"shots_on_target":3,"corner_kicks":2,"fouls":{{{fouls}}},"yellow_cards":1} } }""";

    // Low team numbers take more corners, so a working model has something to find.
    public static List<StatMatch> League(int seasons)
    {
        Random random = new(3);
        List<StatMatch> matches = [];

        for (int season = 0; season < seasons; season++)
        {
            int day = 0;

            for (int home = 1; home <= Teams; home++)
            {
                for (int away = 1; away <= Teams; away++)
                {
                    if (home == away)
                    {
                        continue;
                    }

                    StatMatch match = Match(matches.Count + 1, 2023 + season, day++, home, away);
                    match.Status = StatMatchStatus.Finished;
                    match.HasStats = true;
                    match.HomeGoals = random.Next(0, 4);
                    match.AwayGoals = random.Next(0, 3);
                    match.HomeCorners = random.Next(0, 3) + (home <= Teams / 2 ? 6 : 2);
                    match.AwayCorners = random.Next(0, 3) + (away <= Teams / 2 ? 3 : 1);
                    matches.Add(match);
                }
            }
        }

        Shuffle(matches, random);
        return matches.OrderBy(m => m.Start).ToList();
    }

    public static StatMatch Match(long id, int season, int day, int home, int away) => new()
    {
        Id = id,
        LeagueId = 2,
        Season = season,
        Start = FirstSeason.AddYears(season - 2023).AddDays(day),
        HomeId = home,
        Home = $"Team{home}",
        AwayId = away,
        Away = $"Team{away}"
    };

    private static void Shuffle(List<StatMatch> matches, Random random)
    {
        foreach (IGrouping<int, StatMatch> season in matches.GroupBy(m => m.Season))
        {
            StatMatch[] shuffled = season.OrderBy(_ => random.Next()).ToArray();

            for (int i = 0; i < shuffled.Length; i++)
            {
                shuffled[i].Start = FirstSeason.AddYears(season.Key - 2023).AddDays(i * 0.55);
            }
        }
    }
}
