using System.Net;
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

public class EuroMillionsArchiveTests
{
    // Three real rows (30/12/2014, 26/12/2014, 23/12/2014) copied from the yearly archive page.
    private const string Rows = @"<tr class=""resultRow"" onclick=""getURL(this)"" title=""Mais detalhes do PremiaÃ§Ã£o do sorteio de 30 de dezembro de 2014""> <td class=""date noBefore""> <a href=""/pt/resultados/30-12-2014"" title=""Mais detalhes do PremiaÃ§Ã£o do sorteio de 30 de dezembro de 2014""> <strong style=""font-size: 1.2em;"">TerÃ§a-feira</strong> 30 de dezembro de 2014 </a> </td> <td class=""centred"" data-title=""Sorteio""> 104/2014 </td> <td class=""centred noBefore""> <ul class=""balls""> <li class=""resultBall ball small"">6</li> <li class=""resultBall ball small"">18</li> <li class=""resultBall ball small"">39</li> <li class=""resultBall ball small"">44</li> <li class=""resultBall ball small"">50</li> <li class=""resultBall lucky-star small"">8</li> <li class=""resultBall lucky-star small"">11</li> </ul> </td> <td class=""centred"" data-title=""Jackpot""> <strong style=""font-size: 1.3em;"">&euro; 15.000.000</strong> <br><span style=""color: #D00; font-size: 0.9em;"">Jackpot ganho!</span> <span class=""mobile""><br><span class=""link"" style=""margin-top: 10px; color: #0042B0;"">DistribuiÃ§Ã£o do PremiaÃ§Ã£o</span></span> </td> </tr>
<tr class=""resultRow"" onclick=""getURL(this)"" title=""Mais detalhes do PremiaÃ§Ã£o do sorteio de 26 de dezembro de 2014""> <td class=""date noBefore""> <a href=""/pt/resultados/26-12-2014"" title=""Mais detalhes do PremiaÃ§Ã£o do sorteio de 26 de dezembro de 2014""> <strong style=""font-size: 1.2em;"">Sexta-feira</strong> 26 de dezembro de 2014 </a> </td> <td class=""centred"" data-title=""Sorteio""> 103/2014 </td> <td class=""centred noBefore""> <ul class=""balls""> <li class=""resultBall ball small"">17</li> <li class=""resultBall ball small"">26</li> <li class=""resultBall ball small"">27</li> <li class=""resultBall ball small"">45</li> <li class=""resultBall ball small"">49</li> <li class=""resultBall lucky-star small"">2</li> <li class=""resultBall lucky-star small"">3</li> </ul> </td> <td class=""centred"" data-title=""Jackpot""> <strong style=""font-size: 1.3em;"">&euro; 25.234.535</strong> <br><span style=""color: #D00; font-size: 0.9em;"">Jackpot ganho!</span> <span class=""mobile""><br><span class=""link"" style=""margin-top: 10px; color: #0042B0;"">DistribuiÃ§Ã£o do PremiaÃ§Ã£o</span></span> </td> </tr>
<tr class=""resultRow"" onclick=""getURL(this)"" title=""Mais detalhes do PremiaÃ§Ã£o do sorteio de 23 de dezembro de 2014""> <td class=""date noBefore""> <a href=""/pt/resultados/23-12-2014"" title=""Mais detalhes do PremiaÃ§Ã£o do sorteio de 23 de dezembro de 2014""> <strong style=""font-size: 1.2em;"">TerÃ§a-feira</strong> 23 de dezembro de 2014 </a> </td> <td class=""centred"" data-title=""Sorteio""> 102/2014 </td> <td class=""centred noBefore""> <ul class=""balls""> <li class=""resultBall ball small"">8</li> <li class=""resultBall ball small"">9</li> <li class=""resultBall ball small"">19</li> <li class=""resultBall ball small"">25</li> <li class=""resultBall ball small"">49</li> <li class=""resultBall lucky-star small"">2</li> <li class=""resultBall lucky-star small"">10</li> </ul> </td> <td class=""centred"" data-title=""Jackpot""> <strong style=""font-size: 1.3em;"">&euro; 15.000.000</strong> <span class=""mobile""><br><span class=""link"" style=""margin-top: 10px; color: #0042B0;"">DistribuiÃ§Ã£o do PremiaÃ§Ã£o</span></span> </td> </tr>";

    private static string Page(string rows) => "<html><body><table><tbody>" + rows + "</tbody></table></body></html>";

    [Fact]
    public void Parse_ReadsDateNumbersStarsAndTheDrawNumberFromRealMarkup()
    {
        ArchiveParseResult result = EuroMillionsArchiveParser.Parse(Page(Rows));

        result.Errors.Should().BeEmpty();
        result.RowCount.Should().Be(3);
        result.HighestDrawNumber.Should().Be(104);
        EuroMillionsDrawDto first = result.Draws.First(d => d.Date == new DateOnly(2014, 12, 30));
        first.Numbers.Should().Equal(6, 18, 39, 44, 50);
        first.Stars.Should().Equal(8, 11);
    }

    [Fact]
    public void Parse_RejectsARowWhoseDateIsNotADrawDay_AndKeepsTheOthers()
    {
        string tampered = Rows.Replace("30-12-2014", "31-12-2014");

        ArchiveParseResult result = EuroMillionsArchiveParser.Parse(Page(tampered));

        result.Draws.Should().HaveCount(2);
        result.Errors.Should().ContainSingle().Which.Reason.Should().Contain("dia de sorteio");
    }

    [Fact]
    public void Parse_OnAPageWithoutRows_ReportsZeroRows() =>
        EuroMillionsArchiveParser.Parse("<html><body>nothing</body></html>").RowCount.Should().Be(0);

    [Theory]
    [InlineData("2026-12-16T10:00:00Z", "2026-12-15")]
    [InlineData("2026-12-18T12:00:00Z", "2026-12-15")]
    [InlineData("2026-12-19T09:00:00Z", "2026-12-18")]
    public void LatestExpectedDraw_IsTheLastDrawDayStrictlyBeforeToday(string now, string expected) =>
        EuroMillionsSchedule.LatestExpectedDraw(DateTimeOffset.Parse(now)).Should().Be(DateOnly.Parse(expected));

    private const string Password = "Str0ng!Passw0rd";

    private static async Task<HttpClient> SignIn(WebApplicationFactory<Program> factory)
    {
        HttpClient client = factory.CreateClient();
        (await client.PostAsJsonAsync("/api/auth/register", new { email = "owner@example.com", password = Password })).EnsureSuccessStatusCode();
        string token = (await (await client.PostAsJsonAsync("/api/auth/login", new { email = "owner@example.com", password = Password })).Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("accessToken").GetString()!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static WebApplicationFactory<Program> WithArchive(TraderFactory factory, IEuroMillionsArchive archive) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IEuroMillionsArchive>();
            services.AddSingleton(archive);
            services.Configure<EuroMillionsSyncOptions>(o => o.RequestDelay = TimeSpan.Zero);
        }));

    [Fact]
    public async Task Sync_StoresTheArchiveDrawsOnceAndSecondRunAddsNothing()
    {
        await using TraderFactory factory = new();
        IEuroMillionsArchive archive = Substitute.For<IEuroMillionsArchive>();
        archive.GetYearHtmlAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(Page(Rows));
        using WebApplicationFactory<Program> app = WithArchive(factory, archive);
        HttpClient client = await SignIn(app);

        EuroMillionsSyncResult first = (await (await client.PostAsync("/api/euromillions/sync", null)).Content.ReadFromJsonAsync<EuroMillionsSyncResult>())!;
        EuroMillionsSyncResult second = (await (await client.PostAsync("/api/euromillions/sync", null)).Content.ReadFromJsonAsync<EuroMillionsSyncResult>())!;

        first.Failure.Should().BeNull();
        first.Added.Should().Be(3);
        first.YearsFetched.Should().BeGreaterThan(20);
        second.Added.Should().Be(0);
        second.YearsFetched.Should().BeLessThan(first.YearsFetched);
        (await client.GetFromJsonAsync<EuroMillionsStatsDto>("/api/euromillions/stats"))!.Draws.Should().Be(3);
    }

    [Fact]
    public async Task Sync_WhenTheSiteFails_ReportsItInsteadOfThrowing()
    {
        await using TraderFactory factory = new();
        IEuroMillionsArchive archive = Substitute.For<IEuroMillionsArchive>();
        archive.GetYearHtmlAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns<string>(_ => throw new HttpRequestException("503"));
        using WebApplicationFactory<Program> app = WithArchive(factory, archive);
        HttpClient client = await SignIn(app);

        EuroMillionsSyncResult result = (await (await client.PostAsync("/api/euromillions/sync", null)).Content.ReadFromJsonAsync<EuroMillionsSyncResult>())!;

        result.Failure.Should().Contain("2004");
        result.Added.Should().Be(0);
    }

    [Fact]
    public async Task Sync_WhenThePageLayoutChanges_ReportsAFormatProblem()
    {
        await using TraderFactory factory = new();
        IEuroMillionsArchive archive = Substitute.For<IEuroMillionsArchive>();
        archive.GetYearHtmlAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns("<html>redesigned</html>");
        using WebApplicationFactory<Program> app = WithArchive(factory, archive);
        HttpClient client = await SignIn(app);

        EuroMillionsSyncResult result = (await (await client.PostAsync("/api/euromillions/sync", null)).Content.ReadFromJsonAsync<EuroMillionsSyncResult>())!;

        result.Failure.Should().Contain("formato");
    }
}
