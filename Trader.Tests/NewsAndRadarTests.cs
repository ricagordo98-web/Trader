using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Trader.Core.Bets;
using Trader.Infrastructure.Bets;

namespace Trader.Tests;

public class NewsForecastTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
    private static readonly OutcomeProbabilities Market = new(0.5, 0.3, 0.2);

    [Fact]
    public void FeedParser_CleansMarkup_AndSkipsUnsafeOrUndatedItems()
    {
        const string xml = """
            <rss><channel>
              <item><title>&lt;![CDATA[ Saka falha jogo ]]&gt;</title><link>https://example.test/1</link><pubDate>Wed, 23 Dec 2026 10:00:00 GMT</pubDate><description><![CDATA[<img src="x"/> Lesão   muscular]]></description></item>
              <item><title>Bad link</title><link>javascript:alert(1)</link><pubDate>Wed, 23 Dec 2026 10:00:00 GMT</pubDate></item>
              <item><title>No date</title><link>https://example.test/2</link></item>
            </channel></rss>
            """;

        FootballHeadline headline = FootballFeedParser.Parse("BBC", xml).Should().ContainSingle().Subject;

        headline.Title.Should().Be("Saka falha jogo");
        headline.Summary.Should().Be("Lesão muscular");
    }

    [Fact]
    public void Selector_KeepsOnlyRecentTeamNewsOfTheTeams()
    {
        IReadOnlyList<FootballHeadline> selected = HeadlineSelector.For("Manchester United", "Everton",
        [
            Headline("Everton open new stand", Now.AddHours(-1)),
            Headline("Man injured: Manchester United striker ruled out", Now.AddHours(-20)),
            Headline("Manchester City beat Newcastle United", Now.AddHours(-1)),
            Headline("Everton injury news", Now.AddHours(-80)),
            Headline("Everton suspended", Now.AddHours(1)),
            Headline("Everton women striker injured", Now),
            Headline("Everton striker suspended", Now)
        ], Now);

        selected.Select(h => h.Title).Should().Equal("Man injured: Manchester United striker ruled out");
    }

    [Fact]
    public void Selector_EverydayWordNames_NeedTheOtherTeamToo()
    {
        HeadlineSelector.For("CD Nacional", "Estoril", [Headline("Seleção nacional com um lesionado", Now)], Now).Should().BeEmpty();
        HeadlineSelector.For("CD Nacional", "Estoril", [Headline("Nacional recebe o Estoril com um lesionado", Now)], Now).Should().ContainSingle();
    }

    [Theory]
    [InlineData("""{"headline":1,"team":"home","player":"Brobbey","status":"out","key":true}""", 1)]
    [InlineData("""{"headline":"1","team":"home","player":"Brobbey","status":"out","key":false}""", 1)]
    [InlineData("""{"headline":1,"team":"home","player":"Someone Else","status":"out","key":true}""", 0)]
    [InlineData("""{"headline":1,"team":"away","player":"Brobbey","status":"out","key":true}""", 0)]
    [InlineData("""{"headline":1,"team":"home","player":"Sunderland","status":"out","key":true}""", 0)]
    [InlineData("""{"headline":2,"team":"home","player":"Brobbey","status":"out","key":true}""", 0)]
    [InlineData("""{"headline":1,"team":"home","player":"Brobbey","status":"7","key":true}""", 0)]
    [InlineData("3", 0)]
    public void Read_KeepsOnlyFactsWrittenInTheHeadline(string player, int expected) =>
        NewsPrompt.Read($$"""{"players":[{{player}}]}""", Fixture, [Headline("Sunderland lose Brobbey to injury", Now)]).Should().HaveCount(expected);

    [Theory]
    [InlineData("Brobbey gets closer to a return for Sunderland", 0)]
    [InlineData("Brobbey returns for Sunderland", 1)]
    public void Read_PlayerOnlyCloseToReturning_IsNotBack(string title, int expected) =>
        NewsPrompt.Read("""{"players":[{"headline":1,"team":"home","player":"Brobbey","status":"back","key":true}]}""", Fixture, [Headline(title, Now)]).Should().HaveCount(expected);

    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"players":{}}""")]
    public void Read_InvalidAnswer_ReturnsNothing(string? json) =>
        NewsPrompt.Read(json, Fixture, [Headline("a", Now)]).Should().BeEmpty();

    [Fact]
    public void Adjust_MovesAgainstTheTeamThatLosesPlayers_UpToTheLimit()
    {
        PlayerNews missing = new(Headline("a", Now), true, "Brobbey", PlayerStatus.Out, true);

        NewsForecast one = NewsAdjuster.Adjust(Fixture, Market, [missing])!;
        NewsForecast many = NewsAdjuster.Adjust(Fixture, Market, Enumerable.Repeat(missing, 9).ToList())!;
        NewsForecast back = NewsAdjuster.Adjust(Fixture, Market, [missing with { Status = PlayerStatus.Back }])!;

        one.Probabilities.Home.Should().BeApproximately(0.479, 1e-6);
        one.Probabilities.Away.Should().BeApproximately(0.23, 1e-6);
        one.Reason.Should().Be("Sunderland: Brobbey fora.");
        many.Probabilities.Away.Should().BeApproximately(0.2 + NewsAdjuster.MaxShift, 1e-6);
        back.Probabilities.Home.Should().BeApproximately(0.515, 1e-6);
    }

    [Fact]
    public void Adjust_WithoutNetEffect_Abstains()
    {
        PlayerNews home = new(Headline("a", Now), true, "A", PlayerStatus.Out, true);

        NewsAdjuster.Adjust(Fixture, Market, []).Should().BeNull();
        NewsAdjuster.Adjust(Fixture, Market, [home, home with { HomeTeam = false, Player = "B" }]).Should().BeNull();
    }

    private static readonly ForecastMatch Fixture = new() { Home = "Sunderland", Away = "Everton", Start = Now.AddHours(5) };
    private static FootballHeadline Headline(string title, DateTimeOffset at) => new("BBC", title, string.Empty, $"https://example.test/{title.Length}", at);
}

public class ValueRadarTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Start = Now.AddHours(5);
    private static readonly ReferencePrice Reference = new(Start, "A", "B", new OutcomeProbabilities(0.5, 0.3, 0.2), "Pinnacle", 1, Now);

    [Fact]
    public void Find_UsesTheBestPriceAboveTheThreshold()
    {
        ValueSignal signal = ValueRadar.Find([new BookPrice("Betclic", 2.02, 3.2, 4.8, Now), new BookPrice("Placard", 2.10, 3.1, 4.9, Now)], Reference, Now).Should().ContainSingle().Subject;

        signal.Source.Should().Be("Placard");
        signal.Outcome.Should().Be(0);
    }

    [Fact]
    public void Find_IgnoresStalePricesAndImplausibleGaps()
    {
        ValueRadar.Find([new BookPrice("Placard", 2.10, 3.1, 4.9, Now.AddHours(-2))], Reference, Now).Should().BeEmpty();
        ValueRadar.Find([new BookPrice("Placard", 2.10, 3.1, 4.9, Now.AddHours(2))], Reference, Now.AddHours(2)).Should().BeEmpty();
        ValueRadar.Find([new BookPrice("Placard", 2.60, 3.1, 4.9, Now)], Reference, Now).Should().BeEmpty();
    }

    [Fact]
    public void Parser_PrefersTheSharpBook_OtherwiseNeedsSeveralBooks()
    {
        ReferenceOddsParser.Parse(Json("pinnacle", "x"), Now).Should().ContainSingle(r => r.Source == "Pinnacle");
        ReferenceOddsParser.Parse(Json("a", "b", "c", "d"), Now).Should().BeEmpty();
        ReferencePrice consensus = ReferenceOddsParser.Parse(Json("a", "b", "c", "d", "e"), Now).Should().ContainSingle().Subject;
        consensus.Books.Should().Be(5);
        consensus.Fair.Home.Should().BeGreaterThan(consensus.Fair.Away);
        consensus.Fair.Draw.Should().BeInRange(0.2, 0.3);
    }

    [Theory]
    [InlineData("Portugal - Primeira Liga", "soccer_portugal_primeira_liga")]
    [InlineData("Portugal - Liga Portugal 2", null)]
    [InlineData("Premier League", "soccer_epl")]
    [InlineData("Alemanha - 2. Bundesliga", null)]
    [InlineData("La Liga", "soccer_spain_la_liga")]
    [InlineData("Brasil - Série A", null)]
    public void SportFor_MapsOnlyTheKnownLeagues(string competition, string? expected) =>
        ReferenceLeagues.SportFor(competition).Should().Be(expected);

    [Theory]
    [InlineData("Marselha", "Olympique de Marseille", true)]
    [InlineData("Bayern Munique", "Bayern München", true)]
    [InlineData("Sporting CP", "Sporting Lisbon", true)]
    [InlineData("Manchester City", "Manchester United", false)]
    public void SameTeam_UnderstandsOtherSpellings(string left, string right, bool expected) =>
        OddsMatcher.SameTeam(left, right).Should().Be(expected);

    [Fact]
    public async Task ReferenceOdds_AsksOnlyForLeaguesWithMatchesSoon_AndStopsNearTheCreditLimit()
    {
        CreditHandler handler = new();
        IHttpClientFactory factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Arg.Any<string>()).Returns(_ => new HttpClient(handler, false) { BaseAddress = new Uri("https://example.test/") });
        ReferenceOdds odds = new(factory, Options.Create(new ReferenceOddsOptions { ApiKey = "key" }), new FixedTime(), NullLogger<ReferenceOdds>.Instance);
        ForecastMatch[] matches = [Match("Premier League", 3), Match("Premier League", 5), Match("La Liga", 40), Match("Japão - J1", 2)];

        IReadOnlyList<string> due = odds.Due(matches);
        await odds.RefreshAsync(due, default);

        due.Should().Equal("soccer_epl");
        handler.Urls.Should().ContainSingle(u => !u.Contains("key"));
        odds.Prices.Should().ContainSingle();
        odds.CreditsLeft.Should().Be(9);
        odds.Due([Match("La Liga", 3)]).Should().BeEmpty();
    }

    private static ForecastMatch Match(string competition, int hours) => new() { Competition = competition, Start = Now.AddHours(hours) };

    private static string Json(params string[] books) =>
        $$"""[{"commence_time":"2026-12-23T17:00:00Z","home_team":"A","away_team":"B","bookmakers":[{{string.Join(',', books.Select(b => $$"""{"key":"{{b}}","markets":[{"key":"h2h","outcomes":[{"name":"B","price":4.2},{"name":"A","price":1.9},{"name":"Draw","price":3.6}]}]}"""))}}]}]""";

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class CreditHandler : HttpMessageHandler
    {
        public List<string> Urls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Urls.Add(request.RequestUri!.ToString());
            HttpResponseMessage response = new(HttpStatusCode.OK) { Content = new StringContent(Json("pinnacle"), Encoding.UTF8, "application/json") };
            response.Headers.Add("x-requests-remaining", "9");
            return Task.FromResult(response);
        }
    }
}
