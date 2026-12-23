using System.Net.Http.Headers;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using Trader.Core.Abstractions;
using Trader.Core.Bets;
using Trader.Infrastructure.Bets;

namespace Trader.Tests;

public class EuroDreamsTests
{
    // Three real rows (29/12/2025, 25/12/2025, 22/12/2025) copied from the yearly archive page.
    private const string Rows = @"<tr class=""resultRow"" onclick=""getURL(this)"" title=""Mais detalhes do PremiaÃ§Ã£o do sorteio de 29 de dezembro de 2025""> <td class=""date noBefore""> <a href=""/pt/eurodreams/resultados/29-12-2025"" title=""Mais detalhes do PremiaÃ§Ã£o do sorteio de 29 de dezembro de 2025""> <strong style=""font-size: 1.2em;"">Segunda-feira</strong> 29 de dezembro de 2025 </a> </td> <td class=""centred"" data-title=""Sorteio""> 104/2025 </td> <td class=""centred noBefore""> <ul class=""balls""> <li class=""resultBall eurodreams ball small"">5</li> <li class=""resultBall eurodreams ball small"">8</li> <li class=""resultBall eurodreams ball small"">16</li> <li class=""resultBall eurodreams ball small"">19</li> <li class=""resultBall eurodreams ball small"">24</li> <li class=""resultBall eurodreams ball small"">39</li> <li class=""resultBall eurodreams dream-number small"">2</li> </ul> <span class=""mobile""><br><span class=""link"" style=""margin-top: 10px; color: #0042B0;"">DistribuiÃ§Ã£o do PremiaÃ§Ã£o</span></span> </td> </tr>
<tr class=""resultRow"" onclick=""getURL(this)"" title=""Mais detalhes do PremiaÃ§Ã£o do sorteio de 25 de dezembro de 2025""> <td class=""date noBefore""> <a href=""/pt/eurodreams/resultados/25-12-2025"" title=""Mais detalhes do PremiaÃ§Ã£o do sorteio de 25 de dezembro de 2025""> <strong style=""font-size: 1.2em;"">Quinta-feira</strong> 25 de dezembro de 2025 </a> </td> <td class=""centred"" data-title=""Sorteio""> 103/2025 </td> <td class=""centred noBefore""> <ul class=""balls""> <li class=""resultBall eurodreams ball small"">8</li> <li class=""resultBall eurodreams ball small"">9</li> <li class=""resultBall eurodreams ball small"">11</li> <li class=""resultBall eurodreams ball small"">13</li> <li class=""resultBall eurodreams ball small"">37</li> <li class=""resultBall eurodreams ball small"">39</li> <li class=""resultBall eurodreams dream-number small"">4</li> </ul> <span class=""mobile""><br><span class=""link"" style=""margin-top: 10px; color: #0042B0;"">DistribuiÃ§Ã£o do PremiaÃ§Ã£o</span></span> </td> </tr>
<tr class=""resultRow"" onclick=""getURL(this)"" title=""Mais detalhes do PremiaÃ§Ã£o do sorteio de 22 de dezembro de 2025""> <td class=""date noBefore""> <a href=""/pt/eurodreams/resultados/22-12-2025"" title=""Mais detalhes do PremiaÃ§Ã£o do sorteio de 22 de dezembro de 2025""> <strong style=""font-size: 1.2em;"">Segunda-feira</strong> 22 de dezembro de 2025 </a> </td> <td class=""centred"" data-title=""Sorteio""> 102/2025 </td> <td class=""centred noBefore""> <ul class=""balls""> <li class=""resultBall eurodreams ball small"">4</li> <li class=""resultBall eurodreams ball small"">11</li> <li class=""resultBall eurodreams ball small"">24</li> <li class=""resultBall eurodreams ball small"">27</li> <li class=""resultBall eurodreams ball small"">34</li> <li class=""resultBall eurodreams ball small"">35</li> <li class=""resultBall eurodreams dream-number small"">5</li> </ul> <span class=""mobile""><br><span class=""link"" style=""margin-top: 10px; color: #0042B0;"">DistribuiÃ§Ã£o do PremiaÃ§Ã£o</span></span> </td> </tr>";

    private static string Page(string rows) => "<html><body><table><tbody>" + rows + "</tbody></table></body></html>";

    [Fact]
    public void Parse_ReadsSixNumbersTheDreamNumberAndTheDrawNumberFromRealMarkup()
    {
        DreamsArchiveParseResult result = EuroDreamsArchiveParser.Parse(Page(Rows));

        result.Errors.Should().BeEmpty();
        result.RowCount.Should().Be(3);
        result.HighestDrawNumber.Should().Be(104);
        EuroDreamsDrawDto first = result.Draws.Single(d => d.Date == new DateOnly(2025, 12, 29));
        first.Numbers.Should().Equal(5, 8, 16, 19, 24, 39);
        first.Dream.Should().Be(2);
    }

    [Fact]
    public void Parse_RejectsADateThatIsNotAMondayOrThursday()
    {
        DreamsArchiveParseResult result = EuroDreamsArchiveParser.Parse(Page(Rows.Replace("29-12-2025", "30-12-2025")));

        result.Draws.Should().HaveCount(2);
        result.Errors.Should().ContainSingle().Which.Reason.Should().Contain("segunda ou quinta");
    }

    [Fact]
    public void Odds_JackpotMatchesTheCombinatorics()
    {
        EuroDreamsOdds.JackpotOneIn.Should().Be(3_838_380.0 * 5);
        TotolotoFacts.JackpotOneIn.Should().Be(1_906_884.0 * 13);
    }

    [Theory]
    [InlineData("2026-12-17", "2026-12-14")]
    [InlineData("2026-12-18", "2026-12-17")]
    [InlineData("2026-12-22", "2026-12-21")]
    public void LatestExpectedDraw_IsTheLastMondayOrThursdayBeforeToday(string today, string expected) =>
        EuroDreamsSchedule.LatestExpectedDraw(DateTimeOffset.Parse(today + "T10:00:00Z")).Should().Be(DateOnly.Parse(expected));

    [Fact]
    public void Stats_CountsEachNumberAndNeedsEnoughDrawsForTheFairnessTest()
    {
        List<EuroDreamsDrawDto> draws = [new(new DateOnly(2025, 12, 29), [1, 2, 3, 4, 5, 6], 2), new(new DateOnly(2025, 12, 25), [1, 7, 8, 9, 10, 11], 5)];

        EuroDreamsStatsDto stats = EuroDreamsStats.Calculate(draws);

        stats.Numbers.Single(n => n.Value == 1).Count.Should().Be(2);
        stats.Dreams.Single(d => d.Value == 5).Count.Should().Be(1);
        stats.NumbersTest.Should().BeNull();
    }

    private const string Password = "Str0ng!Passw0rd";

    [Fact]
    public async Task Sync_StoresDrawsOnceThroughTheApi()
    {
        await using TraderFactory factory = new();
        IEuroDreamsArchive archive = Substitute.For<IEuroDreamsArchive>();
        archive.GetYearHtmlAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(Page(Rows));
        using WebApplicationFactory<Program> app = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IEuroDreamsArchive>();
            services.AddSingleton(archive);
            services.Configure<EuroMillionsSyncOptions>(o => o.RequestDelay = TimeSpan.Zero);
        }));
        HttpClient client = app.CreateClient();
        (await client.PostAsJsonAsync("/api/auth/register", new { email = "owner@example.com", password = Password })).EnsureSuccessStatusCode();
        string token = (await (await client.PostAsJsonAsync("/api/auth/login", new { email = "owner@example.com", password = Password })).Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("accessToken").GetString()!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        EuroMillionsSyncResult first = (await (await client.PostAsync("/api/eurodreams/sync", null)).Content.ReadFromJsonAsync<EuroMillionsSyncResult>())!;
        EuroMillionsSyncResult second = (await (await client.PostAsync("/api/eurodreams/sync", null)).Content.ReadFromJsonAsync<EuroMillionsSyncResult>())!;

        first.Failure.Should().BeNull();
        first.Added.Should().Be(3);
        second.Added.Should().Be(0);
        (await client.GetFromJsonAsync<EuroDreamsStatsDto>("/api/eurodreams/stats"))!.Draws.Should().Be(3);
    }
}
