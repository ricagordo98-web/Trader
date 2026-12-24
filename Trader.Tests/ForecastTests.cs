using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Trader.Core.Abstractions;
using Trader.Core.Bets;
using Trader.Infrastructure.Bets;
using Trader.Infrastructure.Persistence;

namespace Trader.Tests;

public class ForecastModelTests
{
    [Fact]
    public void FairOdds_RemovesTheMarginAndTakesMoreFromTheOutsider()
    {
        OutcomeProbabilities fair = FairOdds.FromOdds(1.40, 4.80, 8.00)!;
        double sum = 1 / 1.40 + 1 / 4.80 + 1 / 8.00;

        (fair.Home + fair.Draw + fair.Away).Should().BeApproximately(1, 1e-9);
        fair.Home.Should().BeGreaterThan(1 / 1.40 / sum);
        fair.Away.Should().BeLessThan(1 / 8.00 / sum);
        FairOdds.FromOdds(1, 3, 3).Should().BeNull();
    }

    [Theory]
    [InlineData(1.40, 4.80, 8.00)]
    [InlineData(2.60, 3.20, 2.80)]
    [InlineData(6.50, 4.33, 1.42)]
    public void GoalModel_ReproducesTheOutcomeProbabilitiesItWasBuiltFrom(double home, double draw, double away)
    {
        OutcomeProbabilities market = FairOdds.FromOdds(home, draw, away)!;

        GoalForecast goals = GoalModel.FromOutcome(market);
        OutcomeProbabilities rebuilt = GoalModel.Outcome(goals.ExpectedHome, goals.ExpectedAway);

        rebuilt.Home.Should().BeApproximately(market.Home, 0.005);
        rebuilt.Draw.Should().BeApproximately(market.Draw, 0.005);
        goals.Over25.Should().BeInRange(0.3, 0.75);
        goals.TopScores.Should().HaveCount(3).And.BeInDescendingOrder(s => s.Probability);
    }

    [Fact]
    public void Ratings_LearnTheStrongerTeam_AndAbstainWithoutHistory()
    {
        DateTimeOffset start = new(2026, 8, 1, 18, 0, 0, TimeSpan.Zero);
        List<FootballFixture> played = Enumerable.Range(0, 20)
            .Select(i => i % 2 == 0 ? Fixture(start.AddDays(i), 1, 2, 3, 0) : Fixture(start.AddDays(i), 2, 1, 0, 2))
            .ToList();

        TeamRatings ratings = TeamRatings.Build(played);

        ratings.Predict(Fixture(start.AddDays(30), 1, 2, null, null))!.Home.Should().BeGreaterThan(0.6);
        ratings.Predict(Fixture(start.AddDays(30), 1, 99, null, null)).Should().BeNull();
    }

    [Fact]
    public void RandomForecaster_IsReproducibleAndSumsToOne()
    {
        OutcomeProbabilities first = RandomForecaster.Predict("abc");

        RandomForecaster.Predict("abc").Should().Be(first);
        RandomForecaster.Predict("abd").Should().NotBe(first);
        (first.Home + first.Draw + first.Away).Should().BeApproximately(1, 1e-9);
    }

    [Fact]
    public void Arena_BetterForecaster_NeedsEnoughMatchesBeforeAVerdict()
    {
        ForecastArena.Evaluate(ForecasterKind.Ratings, Settled(50)).Verdict.Should().Contain("Cedo demais");
        ArenaStanding standing = ForecastArena.Evaluate(ForecasterKind.Ratings, Settled(120));

        standing.Verdict.Should().Be("Melhor do que o mercado");
        standing.MarketGap.Should().BeNegative();
        standing.PaperBets.Should().Be(120);
        standing.Roi.Should().BeApproximately(1.0, 1e-9);
        standing.ClosingBets.Should().Be(120);
    }

    [Fact]
    public void Arena_Market_IsTheReferenceAndNeverBets()
    {
        ArenaStanding standing = ForecastArena.Evaluate(ForecasterKind.Market, Settled(120));

        standing.PaperBets.Should().Be(0);
        standing.MarketGap.Should().BeNull();
    }

    [Fact]
    public void Arena_OddsReadLongBeforeKickoff_DoNotCountAsClosing()
    {
        IReadOnlyList<(ForecastMatch Match, MatchForecast Forecast)> settled = Settled(3);
        settled[0].Match.OddsAt = settled[0].Match.Start.AddHours(-5);

        ForecastArena.Evaluate(ForecasterKind.Ratings, settled).ClosingBets.Should().Be(2);
    }

    [Fact]
    public void Validator_RejectsSumsAwayFromOneAndImpossibleResults()
    {
        ForecastValidator.Validate(new SaveForecastRequest(0.5, 0.3, 0.2)).Should().BeNull();
        ForecastValidator.Validate(new SaveForecastRequest(0.5, 0.3, 0.3)).Should().Contain("100%");
        ForecastValidator.Validate(new SaveForecastRequest(1, 0, 0)).Should().NotBeNull();
        ForecastValidator.Validate(new SaveMatchResultRequest(2, null, false)).Should().NotBeNull();
        ForecastValidator.Validate(new SaveMatchResultRequest(null, null, true)).Should().BeNull();
    }

    [Fact]
    public void Parser_UsesTheScoreAfterNinetyMinutes_AndIgnoresUnfinishedScores()
    {
        IReadOnlyList<FootballFixture> fixtures = FootballDataParser.Parse("PPL", ForecastSamples.Json);

        fixtures.Should().HaveCount(3);
        (fixtures[0].HomeGoals, fixtures[0].AwayGoals).Should().Be((3, 1));
        (fixtures[1].HomeGoals, fixtures[1].AwayGoals).Should().Be((1, 1));
        fixtures[2].HomeGoals.Should().BeNull();
    }

    private static FootballFixture Fixture(DateTimeOffset start, int home, int away, int? homeGoals, int? awayGoals) =>
        new("PPL", start, home, $"Team{home}", $"Team{home}", away, $"Team{away}", $"Team{away}", homeGoals, awayGoals);

    private static IReadOnlyList<(ForecastMatch Match, MatchForecast Forecast)> Settled(int count)
    {
        DateTimeOffset start = new(2026, 12, 1, 18, 0, 0, TimeSpan.Zero);

        return Enumerable.Range(0, count)
            .Select(_ => (
                new ForecastMatch { Start = start, OddsAt = start.AddMinutes(-20), HomeOdds = 1.9, DrawOdds = 3.5, AwayOdds = 4.2, HomeGoals = 2, AwayGoals = 0 },
                new MatchForecast { Home = 0.8, Draw = 0.12, Away = 0.08, HomeOdds = 2.0, DrawOdds = 3.4, AwayOdds = 3.9 }))
            .ToList();
    }
}

public sealed class ForecastServiceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Kickoff = Now.AddHours(6);

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly IOddsService _odds = Substitute.For<IOddsService>();
    private readonly IFootballResults _results = Substitute.For<IFootballResults>();
    private readonly IReferenceOdds _reference = Substitute.For<IReferenceOdds>();
    private readonly INewsForecaster _news = Substitute.For<INewsForecaster>();
    private readonly FakeTime _time = new(Now);

    public ForecastServiceTests()
    {
        _connection.Open();
        using TraderDbContext db = Context();
        db.Database.EnsureCreated();
        _results.Fixtures.Returns([]);
        _results.Ratings.Returns(TeamRatings.Build([]));
        _reference.Prices.Returns([]);
        List(2.0, 3.4, 3.9);
    }

    [Fact]
    public async Task Radar_StoresASignalOnce_KeepsItsFirstPrice_AndTracksTheResult()
    {
        _reference.Prices.Returns(_ => [new ReferencePrice(Kickoff, "Sporting Lisbon", "FC Porto", new OutcomeProbabilities(0.53, 0.25, 0.22), "Pinnacle", 1, _time.Now)]);
        await Get();
        List(2.05, 3.4, 3.8);
        _time.Now = Now.AddMinutes(30);

        ValueSignalDto signal = (await Get()).Radar.Signals.Should().ContainSingle().Subject;

        signal.Outcome.Should().Be(0);
        signal.Price.Should().Be(2.0);
        signal.Edge.Should().BeApproximately(0.06, 1e-9);
        signal.LastSeenAt.Should().Be(_time.Now);
        long id = (await Get()).Upcoming[0].Id;
        _time.Now = Kickoff.AddHours(3);
        await Service().SaveResultAsync(id, new SaveMatchResultRequest(1, 0, false), default);
        RadarOverview radar = (await Get()).Radar;
        radar.Signals.Should().BeEmpty();
        radar.Track.Settled.Should().Be(1);
        radar.Track.Roi.Should().Be(1.0);
    }

    [Fact]
    public async Task News_ForecastIsStoredOnceWithItsEvidence()
    {
        FootballHeadline headline = new("BBC", "Striker ruled out", "", "https://example.test/a", Now);
        _news.Enabled.Returns(true);
        _news.HasNewHeadlines(Arg.Any<ForecastMatch>()).Returns(true);
        _news.PredictAsync(Arg.Any<ForecastMatch>(), Arg.Any<CancellationToken>()).Returns(new NewsForecast(new OutcomeProbabilities(0.4, 0.3, 0.3), "Falta o avançado.", [headline]));
        await Get();

        await Service().ForecastFromNewsAsync(default);
        await Service().ForecastFromNewsAsync(default);

        await _news.Received(1).PredictAsync(Arg.Any<ForecastMatch>(), Arg.Any<CancellationToken>());
        NewsForecastDto stored = (await Get()).Upcoming[0].News!;
        stored.Reason.Should().Be("Falta o avançado.");
        stored.Headlines.Should().ContainSingle(h => h.Url == "https://example.test/a");
    }

    [Fact]
    public async Task Get_KeepsTheFirstForecastButFollowsTheLatestOdds()
    {
        await Get();
        List(1.8, 3.6, 4.6);
        _time.Now = Now.AddHours(1);

        ForecastOverview overview = await Get();

        MatchForecastDto match = overview.Upcoming.Should().ContainSingle().Subject;
        match.HomeOdds.Should().Be(1.8);
        await using TraderDbContext db = Context();
        List<MatchForecast> stored = await db.MatchForecasts.ToListAsync();
        stored.Should().HaveCount(2);
        stored.Should().OnlyContain(f => f.HomeOdds == 2.0);
    }

    [Fact]
    public async Task SaveMine_CanBeChangedUntilKickoff_AndStaysPrivate()
    {
        long id = (await Get()).Upcoming[0].Id;

        (await Service().SaveMineAsync("me", id, new SaveForecastRequest(0.6, 0.2, 0.2), default)).Should().BeNull();
        (await Service().SaveMineAsync("me", id, new SaveForecastRequest(0.5, 0.3, 0.2), default)).Should().BeNull();

        (await Get("me")).Upcoming[0].Mine!.Home.Should().Be(0.5);
        (await Get("other")).Upcoming[0].Mine.Should().BeNull();
        _time.Now = Kickoff;
        (await Service().SaveMineAsync("me", id, new SaveForecastRequest(0.6, 0.2, 0.2), default)).Should().Contain("começou");
    }

    [Fact]
    public async Task ManualResult_IsRefusedBeforeKickoff_ThenSettlesAndCanBeCorrected()
    {
        long id = (await Get()).Upcoming[0].Id;
        (await Service().SaveResultAsync(id, new SaveMatchResultRequest(1, 0, false), default)).Should().NotBeNull();
        _time.Now = Kickoff.AddHours(3);

        (await Get()).Awaiting.Should().ContainSingle();
        (await Service().SaveResultAsync(id, new SaveMatchResultRequest(1, 0, false), default)).Should().BeNull();
        (await Service().SaveResultAsync(id, new SaveMatchResultRequest(2, 2, false), default)).Should().BeNull();

        ForecastOverview overview = await Get();
        overview.Awaiting.Should().BeEmpty();
        overview.Recent.Should().ContainSingle(r => r.HomeGoals == 2 && r.AwayGoals == 2);
        overview.Arena.Single(a => a.Forecaster == ForecasterKind.Market).Matches.Should().Be(1);
    }

    [Fact]
    public async Task AutomaticResult_SettlesByTeamsAndKickoff_AndCannotBeOverwritten()
    {
        long id = (await Get()).Upcoming[0].Id;
        _time.Now = Kickoff.AddHours(3);
        _results.Fixtures.Returns(
        [
            new FootballFixture("PPL", Kickoff, 1, "Sporting Clube de Portugal", "Sporting CP", 2, "FC Porto", "Porto", 0, 1),
            new FootballFixture("PPL", Kickoff.AddDays(1), 1, "Sporting Clube de Portugal", "Sporting CP", 2, "FC Porto", "Porto", 5, 5)
        ]);

        ForecastOverview overview = await Get();

        overview.Recent.Should().ContainSingle(r => r.HomeGoals == 0 && r.AwayGoals == 1 && !r.Manual);
        (await Service().SaveResultAsync(id, new SaveMatchResultRequest(1, 0, false), default)).Should().NotBeNull();
    }

    [Fact]
    public async Task Placard_FillsInWhenBetclicFails_WithoutDuplicatingAKnownMatch()
    {
        await Get();
        _time.Now = Now.AddHours(1);
        OddsMatchDto same = OddsCatalog.ToMatch(new OddsEvent("Placard", "p1", "Liga", "Sporting", "Porto", Kickoff, 1.9, 3.5, 4.0));
        OddsMatchDto other = OddsCatalog.ToMatch(new OddsEvent("Placard", "p2", "Liga", "Braga", "Benfica", Kickoff, 3.0, 3.2, 2.4));
        _odds.RefreshPlacardAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(new OddsSnapshot(
            _time.Now, "Betclic", [], "403", false, null, _time.Now, [same, other]));

        ForecastOverview overview = await Service().GetAsync("me", false, true, default);

        overview.Upcoming.Should().HaveCount(2);
        overview.Upcoming.Single(m => m.Home == "Sporting CP").HomeOdds.Should().Be(1.9);
        overview.Upcoming.Should().OnlyContain(m => m.Source == "Placard");
    }

    [Fact]
    public async Task Results_ForbiddenSeasonsAreSkipped_AndTheKeyGoesInTheHeader()
    {
        RecordingHandler handler = new();
        IHttpClientFactory factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(handler, false) { BaseAddress = new Uri("https://example.test/") });
        FootballDataResults results = new(factory, Options.Create(new FootballDataOptions { ApiKey = "key", RequestSpacing = TimeSpan.Zero }), _time, NullLogger<FootballDataResults>.Instance);

        await results.RefreshAsync(default);
        int calls = handler.Calls;
        await results.RefreshAsync(default);

        results.Note.Should().BeNull();
        results.Fixtures.Should().HaveCount(24);
        handler.Keys.Should().OnlyContain(k => k == "key");
        handler.Calls.Should().Be(calls).And.Be(16);
    }

    public void Dispose() => _connection.Dispose();

    private void List(double home, double draw, double away) =>
        _odds.GetAsync(Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(_ => new OddsSnapshot(
            _time.Now, "Betclic", [OddsCatalog.ToMatch(new OddsEvent("Betclic", "1", "Liga Portugal", "Sporting CP", "FC Porto", Kickoff, home, draw, away))], null, false));

    private Task<ForecastOverview> Get(string user = "me") => Service().GetAsync(user, false, false, default);

    private ForecastService Service() => new(Context(), _odds, _results, _reference, _news, _time);

    private TraderDbContext Context() => new(new DbContextOptionsBuilder<TraderDbContext>().UseSqlite(_connection).Options);

    private sealed class FakeTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }

        public List<string> Keys { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Keys.Add(request.Headers.GetValues("X-Auth-Token").Single());

            return Task.FromResult(request.RequestUri!.Query.Contains("2025")
                ? new HttpResponseMessage(HttpStatusCode.Forbidden)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ForecastSamples.Json, Encoding.UTF8, "application/json") });
        }
    }
}

public static class ForecastSamples
{
    public const string Json = """
        {"matches":[
          {"utcDate":"2026-12-20T18:00:00Z","status":"FINISHED","homeTeam":{"id":1,"name":"FC Porto","shortName":"Porto"},"awayTeam":{"id":2,"name":"SL Benfica","shortName":"Benfica"},
           "score":{"winner":"HOME_TEAM","duration":"REGULAR","fullTime":{"home":3,"away":1}}},
          {"utcDate":"2026-12-21T18:00:00Z","status":"FINISHED","homeTeam":{"id":3,"name":"A","shortName":"A"},"awayTeam":{"id":4,"name":"B","shortName":"B"},
           "score":{"duration":"PENALTY_SHOOTOUT","fullTime":{"home":7,"away":6},"regularTime":{"home":1,"away":1}}},
          {"utcDate":"2026-12-22T18:00:00Z","status":"IN_PLAY","homeTeam":{"id":1,"name":"FC Porto","shortName":"Porto"},"awayTeam":{"id":4,"name":"B","shortName":"B"},
           "score":{"duration":"REGULAR","fullTime":{"home":1,"away":0}}},
          {"utcDate":"2026-12-29T18:00:00Z","status":"SCHEDULED","homeTeam":{"id":null,"name":null},"awayTeam":{"id":4,"name":"B"}}
        ]}
        """;
}
