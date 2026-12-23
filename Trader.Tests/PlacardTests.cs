using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Trader.Core.Abstractions;
using Trader.Core.Bets;
using Trader.Infrastructure.Bets;

namespace Trader.Tests;

[Collection("OddsService")]
public class PlacardTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo Lisbon = PlacardParser.LisbonZone();

    // Trimmed copy of the text of the real rendered page: a live block, an upcoming 1X2 block, a two-way NBA block and a scorer market.
    private const string Rendered = """
        <html><head><style>.a{}</style><script>var x = "27 de dez., 15:30";</script></head><body>
        <div>Marcar a Qualquer Momento</div><div>Nicolas Jackson</div><div>1.60</div>
        <div>Resultados finais</div><div>Indonésia - Liga 1</div><div>Ásia</div><div>1</div><div>X</div><div>2</div><div>2º P</div><div>6</div><div>3</div><div>:</div><div>0</div><div>Madura United</div><div>Persita Tangerang</div><div>2.33</div><div>1.80</div><div>2.80</div>
        <div>Portugal</div><div>Resultado Final</div><div>Portugal - Primeira Liga</div><div>Europa</div><div>1</div><div>X</div><div>2</div>
        <div>27 de dez., 15:30</div><div>Santa Clara</div><div>Estrela Amadora</div><div>1.98</div><div>3.35</div><div>3.50</div>
        <div>Hoje, 18:00</div><div>Maritimo</div><div>SC Braga</div><div>5.00</div><div>3.60</div><div>1.63</div>
        <div>3 de jan., 20:45</div><div>SL Benfica</div><div>Sporting CP</div><div>1.66</div><div>4.20</div><div>4.10</div>
        <div>NBA</div><div>Vencedor do Jogo</div><div>NBA</div><div>Estados Unidos da América</div><div>1</div><div>2</div>
        <div>Amanhã, 00:00</div><div>Charlotte Hornets</div><div>Orlando Magic</div><div>2.14</div><div>1.58</div>
        <div>Premier League</div><div>Reino Unido</div><div>1</div><div>X</div><div>2</div>
        <div>15 de jul., 20:00</div><div>Everton</div><div>Sunderland</div><div>1.81</div><div>3.25</div><div>4.40</div>
        <div>1 de jan., 12:00</div><div>Aston Villa</div><div>Leeds United</div><div>2.12</div><div>3.30</div>
        </body></html>
        """;

    private static OddsMatchDto Betclic(string home, string away, DateTimeOffset start, double h, double d, double a) =>
        OddsCatalog.ToMatch(new OddsEvent("Betclic", "1", "Liga", home, away, start, h, d, a));

    private static OddsEvent Placard(string home, string away, DateTimeOffset start, double h, double d, double a) =>
        new("Placard", $"{start:yyyyMMddHHmm}|{home}|{away}", "Liga", home, away, start, h, d, a);

    [Fact]
    public void Parse_ReadsOnlyUpcomingThreeWayFootballRowsAndIgnoresLiveNbaAndScripts()
    {
        ParsedOdds parsed = PlacardParser.Parse(Rendered, Now, Lisbon);

        parsed.Error.Should().BeNull();
        parsed.Events.Select(e => $"{e.Home}-{e.Away}").Should().Equal("Maritimo-SC Braga", "Santa Clara-Estrela Amadora", "SL Benfica-Sporting CP", "Everton-Sunderland");
        parsed.Events[0].Competition.Should().Be("Portugal - Primeira Liga");
        parsed.Events[0].HomeOdds.Should().Be(5.00);
        parsed.Events[1].AwayOdds.Should().Be(3.50);
    }

    [Fact]
    public void Parse_ResolvesRelativeDaysYearRolloverAndLisbonOffset()
    {
        ParsedOdds parsed = PlacardParser.Parse(Rendered, Now, Lisbon);

        parsed.Events[0].Start.Should().Be(new DateTimeOffset(2026, 12, 18, 18, 0, 0, TimeSpan.Zero));
        parsed.Events[2].Start.Should().Be(new DateTimeOffset(2027, 1, 3, 20, 45, 0, TimeSpan.Zero));

        DateTimeOffset june = new(2026, 6, 20, 12, 0, 0, TimeSpan.Zero);
        OddsEvent summer = PlacardParser.Parse(Rendered, june, Lisbon).Events.Single(e => e.Home == "Everton");
        summer.Start.Should().Be(new DateTimeOffset(2026, 7, 15, 19, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void Parse_WithoutAnyRow_ReportsThatTheFormatMayHaveChanged()
    {
        ParsedOdds parsed = PlacardParser.Parse("<html><body><div>Sem jogos</div></body></html>", Now, Lisbon);

        parsed.Events.Should().BeEmpty();
        parsed.Error.Should().Contain("Placard");
    }

    [Fact]
    public void Attach_PairsSameKickoffAndNormalisedNamesAndKeepsTheRestApart()
    {
        DateTimeOffset kickoff = Now.AddDays(3);
        OddsMatchDto paired = Betclic("Rio Ave FC", "SL Benfica", kickoff, 16.75, 8.75, 1.12);
        OddsMatchDto elsewhere = Betclic("Famalicão", "Estoril", kickoff, 2.2, 3.3, 3.2);
        OddsEvent[] others =
        [
            Placard("Rio Ave", "Benfica", kickoff.AddMinutes(5), 15.00, 8.50, 1.13),
            Placard("Maritimo", "SC Braga", kickoff, 5.00, 3.60, 1.63)
        ];

        OddsAttachment attached = OddsMatcher.Attach([paired, elsewhere], others);

        attached.Matches[0].Placard.Should().NotBeNull();
        attached.Matches[0].Placard!.HomeOdds.Should().Be(15.00);
        attached.Matches[0].Placard!.Suspicious.Should().BeFalse();
        attached.Matches[1].Placard.Should().BeNull();
        attached.Unpaired.Should().ContainSingle().Which.Home.Should().Be("Maritimo");
    }

    [Fact]
    public void Attach_DoesNotPairDifferentKickoffsOnlyOneMatchingTeamOrAmbiguousCandidates()
    {
        DateTimeOffset kickoff = Now.AddDays(3);
        OddsMatchDto match = Betclic("Sporting CP", "SC Braga", kickoff, 1.5, 4.2, 6.5);

        OddsMatcher.Attach([match], [Placard("Sporting CP", "SC Braga", kickoff.AddHours(1), 1.5, 4.2, 6.5)]).Matches[0].Placard.Should().BeNull();
        OddsMatcher.Attach([match], [Placard("Sporting CP", "Boavista", kickoff, 1.5, 4.2, 6.5)]).Matches[0].Placard.Should().BeNull();
        OddsMatcher.Attach([match], [Placard("Sporting CP", "SC Braga", kickoff, 1.5, 4.2, 6.5), Placard("Sporting", "Braga", kickoff, 1.5, 4.2, 6.5)]).Matches[0].Placard.Should().BeNull();
    }

    [Fact]
    public void Attach_FlagsBigDifferencesAndRefusesAPairThatWouldBeRiskFree()
    {
        DateTimeOffset kickoff = Now.AddDays(3);
        OddsMatchDto match = Betclic("Casa", "Fora", kickoff, 2.40, 3.30, 3.00);

        OddsMatcher.Attach([match], [Placard("Casa", "Fora", kickoff, 2.00, 3.30, 3.00)]).Matches[0].Placard!.Suspicious.Should().BeTrue();
        OddsMatcher.Attach([match], [Placard("Casa", "Fora", kickoff, 2.60, 3.50, 3.20)]).Matches[0].Placard.Should().BeNull();
    }

    [Fact]
    public async Task Service_AttachesPlacardOddsAfterRefresh_LimitsReadsAndKeepsBetclicWhenPlacardFails()
    {
        OddsService.ResetCache();
        IBetclicPage page = Substitute.For<IBetclicPage>();
        string state = """{"payload":{"matches":[{"matchId":"1","name":"Rio Ave FC - SL Benfica","matchDateUtc":"2026-12-21T18:45:00.0000000Z","isLive":false,"contestants":[{"name":"Rio Ave FC"},{"name":"SL Benfica"}],"competition":{"name":"Liga","sport":{"code":"football"}},"market":{"name":"Resultado (Tempo Regulamentar)","mainSelections":[{"name":"Rio Ave FC","odds":16.75,"status":1},{"name":"Empate","odds":8.75,"status":1},{"name":"SL Benfica","odds":1.12,"status":1}]}}]}}""";
        page.GetHomeAsync(Arg.Any<CancellationToken>()).Returns($"<html><script id=\"ng-state\" type=\"application/json\">{state}</script></html>");
        IPlacardPage placard = Substitute.For<IPlacardPage>();
        placard.GetRenderedPagesAsync(Arg.Any<CancellationToken>()).Returns(["<div>21 de dez., 18:45</div><div>Rio Ave</div><div>Benfica</div><div>15.00</div><div>8.50</div><div>1.13</div>"]);
        OddsService service = new(page, placard, new FixedClock(Now), NullLogger<OddsService>.Instance);

        OddsSnapshot before = await service.GetAsync(false, CancellationToken.None);
        OddsSnapshot after = await service.RefreshPlacardAsync(false, CancellationToken.None);
        await service.RefreshPlacardAsync(false, CancellationToken.None);

        before.Matches.Single().Placard.Should().BeNull();
        after.Matches.Single().Placard!.AwayOdds.Should().Be(1.13);
        after.PlacardAt.Should().NotBeNull();
        await placard.Received(1).GetRenderedPagesAsync(Arg.Any<CancellationToken>());

        IPlacardPage broken = Substitute.For<IPlacardPage>();
        broken.GetRenderedPagesAsync(Arg.Any<CancellationToken>()).Returns<IReadOnlyList<string>>(_ => throw new PlacardUnavailableException("Sem Edge."));
        OddsSnapshot failed = await new OddsService(page, broken, new FixedClock(Now.AddMinutes(20)), NullLogger<OddsService>.Instance).RefreshPlacardAsync(true, CancellationToken.None);

        failed.PlacardNote.Should().Be("Sem Edge.");
        failed.Matches.Should().ContainSingle();
        OddsService.ResetCache();
    }

    [Fact]
    public async Task EdgePage_WithAMissingConfiguredPath_ReportsPlacardUnavailableWithoutStartingAnything()
    {
        PlacardEdgePage edge = new(Options.Create(new PlacardOptions { EdgePath = @"C:\does-not-exist\msedge.exe" }), NullLogger<PlacardEdgePage>.Instance);

        Func<Task> act = () => edge.GetRenderedPagesAsync(CancellationToken.None);

        await act.Should().ThrowAsync<PlacardUnavailableException>();
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
