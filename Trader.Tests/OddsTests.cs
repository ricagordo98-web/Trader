using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Trader.Core.Abstractions;
using Trader.Core.Bets;
using Trader.Infrastructure.Bets;

namespace Trader.Tests;

[Collection("OddsService")]
public class OddsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    // Trimmed copy of the structure of the real Betclic page state: a valid match, a live match, another market and a mismatched selection name.
    private const string State = """
        {"payload":{"matches":[
          {"matchId":"1","name":"Rio Ave FC - SL Benfica","matchDateUtc":"2026-12-21T18:45:00.0000000Z","isLive":false,
           "contestants":[{"name":"Rio Ave FC"},{"name":"SL Benfica"}],
           "competition":{"name":"Portugal - Liga Portugal","sport":{"code":"football"}},
           "market":{"name":"Resultado (Tempo Regulamentar)","mainSelections":[
             {"name":"Rio Ave FC","odds":16.75,"status":1},{"name":"Empate","odds":8.75,"status":1},{"name":"SL Benfica","odds":1.12,"status":1}]}},
          {"matchId":"2","name":"Frosinone - Lazio","matchDateUtc":"2026-12-21T18:45:00.0000000Z","isLive":true,
           "contestants":[{"name":"Frosinone"},{"name":"Lazio"}],
           "competition":{"name":"Italia - Serie A","sport":{"code":"football"}},
           "market":{"name":"Resultado (Tempo Regulamentar)","mainSelections":[
             {"name":"Frosinone","odds":3.0,"status":1},{"name":"Empate","odds":3.2,"status":1},{"name":"Lazio","odds":2.3,"status":1}]}},
          {"matchId":"3","name":"A - B","matchDateUtc":"2026-12-21T18:45:00.0000000Z","isLive":false,
           "contestants":[{"name":"A"},{"name":"B"}],
           "competition":{"name":"X","sport":{"code":"football"}},
           "market":{"name":"Total de golos","mainSelections":[{"name":"Mais","odds":1.9,"status":1},{"name":"Menos","odds":1.9,"status":1},{"name":"Zero","odds":9.0,"status":1}]}},
          {"matchId":"4","name":"C - D","matchDateUtc":"2026-12-21T18:45:00.0000000Z","isLive":false,
           "contestants":[{"name":"C"},{"name":"D"}],
           "competition":{"name":"X","sport":{"code":"football"}},
           "market":{"name":"Resultado (Tempo Regulamentar)","mainSelections":[{"name":"D","odds":2.0,"status":1},{"name":"Empate","odds":3.0,"status":1},{"name":"C","odds":3.5,"status":1}]}},
          {"matchId":"5","name":"E - F","matchDateUtc":"2026-12-21T18:45:00.0000000Z","isLive":false,
           "contestants":[{"name":"E"},{"name":"F"}],
           "competition":{"name":"Tenis","sport":{"code":"tennis"}},
           "market":{"name":"Resultado (Tempo Regulamentar)","mainSelections":[{"name":"E","odds":1.5,"status":1},{"name":"Empate","odds":4.0,"status":1},{"name":"F","odds":2.5,"status":1}]}}
        ]}}
        """;

    private static string Page(string state) => $"<html><body><script id=\"ng-state\" type=\"application/json\">{state}</script></body></html>";

    [Fact]
    public void Parse_KeepsOnlyUpcomingFootballFullTimeResultsWithMatchingSelectionNames()
    {
        ParsedOdds parsed = BetclicParser.Parse(Page(State), Now);

        parsed.Error.Should().BeNull();
        OddsEvent single = parsed.Events.Should().ContainSingle().Subject;
        single.Home.Should().Be("Rio Ave FC");
        single.Away.Should().Be("SL Benfica");
        single.HomeOdds.Should().Be(16.75);
        single.DrawOdds.Should().Be(8.75);
        single.AwayOdds.Should().Be(1.12);
        single.Start.Should().Be(new DateTimeOffset(2026, 12, 21, 18, 45, 0, TimeSpan.Zero));
    }

    [Fact]
    public void Parse_WhenTheStateIsMissingOrHasNoMatches_ReportsAFormatProblem()
    {
        BetclicParser.Parse("<html>nothing</html>", Now).Error.Should().Contain("formato");
        BetclicParser.Parse(Page("{\"payload\":{}}"), Now).Error.Should().NotBeNull();
        BetclicParser.Parse(Page("not json"), Now).Error.Should().Contain("legíveis");
    }

    [Fact]
    public void ToMatch_ComputesTheMarginAndFairOdds()
    {
        OddsMatchDto match = OddsCatalog.ToMatch(BetclicParser.Parse(Page(State), Now).Events[0]);

        match.Margin.Should().BeApproximately(1 / 16.75 + 1 / 8.75 + 1 / 1.12 - 1, 1e-9);
        match.FairAway.Should().BeGreaterThan(match.AwayOdds);
    }

    private static OddsMatchDto Reference() => OddsCatalog.ToMatch(new OddsEvent("Betclic", "1", "Liga", "Casa", "Fora", Now.AddDays(2), 2.40, 3.30, 3.00));

    [Fact]
    public void Compare_WithSmallDifferences_MarksTheBetterPricePerOutcomeAndIsNotSuspicious()
    {
        OddsComparison comparison = OddsComparer.Compare(Reference(), 2.45, 3.20, 2.95);

        comparison.Suspicious.Should().BeFalse();
        comparison.Legs.Select(l => l.OtherIsBetter).Should().Equal(true, false, false);
        comparison.OtherMargin.Should().BeGreaterThan(0);
    }

    [Fact]
    public void Compare_WithBigDifferencesOrNegativeBestOfBothMargin_IsSuspicious()
    {
        OddsComparer.Compare(Reference(), 3.4, 3.3, 3.0).Suspicious.Should().BeTrue();
        OddsComparison arbitrage = OddsComparer.Compare(Reference(), 2.6, 3.5, 3.2);
        arbitrage.Warning.Should().NotBeNull();
        OddsComparer.Compare(Reference(), 1.0, 3.3, 3.0).Suspicious.Should().BeTrue();
    }

    [Fact]
    public async Task Service_CachesTheResult_LimitsRefreshes_AndReportsNetworkFailures()
    {
        OddsService.ResetCache();
        IBetclicPage page = Substitute.For<IBetclicPage>();
        page.GetHomeAsync(Arg.Any<CancellationToken>()).Returns(Page(State));
        FakeTime time = new(Now);
        OddsService service = new(page, Substitute.For<IPlacardPage>(), time, NullLogger<OddsService>.Instance);

        OddsSnapshot first = await service.GetAsync(false, CancellationToken.None);
        OddsSnapshot second = await service.GetAsync(false, CancellationToken.None);
        time.Now = Now.AddSeconds(30);
        await service.GetAsync(true, CancellationToken.None);

        first.Matches.Should().HaveCount(1);
        second.FromCache.Should().BeTrue();
        await page.Received(1).GetHomeAsync(Arg.Any<CancellationToken>());

        time.Now = Now.AddMinutes(3);
        await service.GetAsync(true, CancellationToken.None);
        await page.Received(2).GetHomeAsync(Arg.Any<CancellationToken>());

        page.GetHomeAsync(Arg.Any<CancellationToken>()).Returns<string>(_ => throw new HttpRequestException("503"));
        time.Now = Now.AddMinutes(10);
        OddsSnapshot failed = await service.GetAsync(true, CancellationToken.None);

        failed.Failure.Should().Contain("503");
        failed.Matches.Should().HaveCount(1);
        OddsService.ResetCache();
    }

    [Fact]
    public async Task Service_WhenBetclicRefuses_WaitsHoursBeforeAskingAgain()
    {
        OddsService.ResetCache();
        IBetclicPage page = Substitute.For<IBetclicPage>();
        page.GetHomeAsync(Arg.Any<CancellationToken>()).Returns<string>(_ => throw new HttpRequestException("403", null, HttpStatusCode.Forbidden));
        FakeTime time = new(Now);
        OddsService service = new(page, Substitute.For<IPlacardPage>(), time, NullLogger<OddsService>.Instance);

        await service.GetAsync(false, CancellationToken.None);
        time.Now = Now.AddHours(1);
        (await service.GetAsync(true, CancellationToken.None)).Failure.Should().Contain("403");
        await page.Received(1).GetHomeAsync(Arg.Any<CancellationToken>());

        time.Now = Now.AddHours(7);
        await service.GetAsync(true, CancellationToken.None);
        await page.Received(2).GetHomeAsync(Arg.Any<CancellationToken>());
        OddsService.ResetCache();
    }

    [Fact]
    public async Task PageClient_DecodesLatin1PagesWithoutBreakingAccents()
    {
        byte[] bytes = Encoding.Latin1.GetBytes("<html>Famalicão</html>");
        using HttpClient http = new(new FixedHandler(bytes)) { BaseAddress = new Uri("https://example.test/") };

        string html = await new BetclicPageClient(http).GetHomeAsync(CancellationToken.None);

        html.Should().Contain("Famalicão");
    }

    private sealed class FixedHandler(byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
    }

    private sealed class FakeTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
