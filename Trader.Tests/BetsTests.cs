using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using FluentAssertions;
using Trader.Core.Bets;

namespace Trader.Tests;

public class EuroMillionsRulesTests
{
    [Theory]
    [InlineData("2015-06-05", 12, false)]
    [InlineData("2015-06-05", 11, true)]
    [InlineData("2020-06-05", 12, true)]
    [InlineData("2008-06-06", 10, false)]
    [InlineData("2008-06-06", 9, true)]
    public void Validate_StarRangeDependsOnTheDrawDate(string date, int star, bool valid)
    {
        string? error = EuroMillionsRules.Validate(DateOnly.Parse(date), [1, 2, 3, 4, 5], [1, star]);

        (error is null).Should().Be(valid);
    }

    [Theory]
    [InlineData("2008-06-04", false)]
    [InlineData("2008-06-06", true)]
    [InlineData("2011-05-10", true)]
    [InlineData("2010-05-11", false)]
    [InlineData("2024-04-03", false)]
    [InlineData("2024-04-02", true)]
    public void IsDrawDay_FridaysAlways_TuesdaysOnlyFromMay2011(string date, bool expected) =>
        EuroMillionsRules.IsDrawDay(DateOnly.Parse(date)).Should().Be(expected);

    [Fact]
    public void Validate_RejectsDuplicatesAndOutOfRangeNumbers()
    {
        EuroMillionsRules.Validate(new DateOnly(2024, 4, 2), [1, 1, 3, 4, 5], [1, 2]).Should().NotBeNull();
        EuroMillionsRules.Validate(new DateOnly(2024, 4, 2), [1, 2, 3, 4, 51], [1, 2]).Should().NotBeNull();
        EuroMillionsRules.Validate(new DateOnly(2024, 4, 2), [1, 2, 3, 4, 5], [3, 3]).Should().NotBeNull();
    }
}

public class EuroMillionsParserTests
{
    [Fact]
    public void Parse_ReadsSeveralDateFormatsAndSkipsAHeader()
    {
        const string text = """
            DrawDate,Ball 1,Ball 2,Ball 3,Ball 4,Ball 5,Lucky Star 1,Lucky Star 2,Draw
            02-Apr-2024,5,12,23,34,45,3,9,1234
            2024-03-29 7 18 29 31 50 1 12
            26/03/2024; 3; 9; 14; 22; 41; 2; 8
            Tuesday 19th March 2024 1 2 3 4 5 6 7
            """;

        (IReadOnlyList<EuroMillionsDrawDto> draws, IReadOnlyList<DrawImportError> errors) = EuroMillionsParser.Parse(text);

        errors.Should().BeEmpty();
        draws.Should().HaveCount(4);
        draws[0].Date.Should().Be(new DateOnly(2024, 4, 2));
        draws[0].Numbers.Should().Equal(5, 12, 23, 34, 45);
        draws[0].Stars.Should().Equal(3, 9);
        draws[1].Stars.Should().Equal(1, 12);
        draws[3].Date.Should().Be(new DateOnly(2024, 3, 19));
    }

    [Fact]
    public void Parse_RejectsNonDrawDaysSwappedMonthAndOldStars_WithAReasonPerLine()
    {
        const string text = """
            03/04/2024,5,12,23,34,45,3,9
            2015-06-05,5,12,23,34,45,3,12
            2024-04-02,5,12,23,34,45,3
            not a draw line
            """;

        (IReadOnlyList<EuroMillionsDrawDto> draws, IReadOnlyList<DrawImportError> errors) = EuroMillionsParser.Parse(text);

        draws.Should().BeEmpty();
        errors.Should().HaveCount(4);
        errors[0].Reason.Should().Contain("dia de sorteio");
        errors[1].Reason.Should().Contain("11");
        errors[2].Reason.Should().Contain("Faltam");
        errors[3].Line.Should().Be(4);
    }
}

public class EuroMillionsMathTests
{
    [Fact]
    public void Odds_JackpotIsOneIn139838160_AndTiersLeaveARealNoPrizeChance()
    {
        EuroMillionsOdds.Tiers.Should().HaveCount(13);
        EuroMillionsOdds.Tiers[0].OneIn.Should().BeApproximately(EuroMillionsOdds.JackpotOneIn, 1);
        EuroMillionsOdds.Tiers.Sum(t => t.Probability).Should().BeApproximately(1 / 13.0, 0.01);
        EuroMillionsOdds.NoPrize.Should().BeGreaterThan(0.9);
        EuroMillionsOdds.Probability(0, 0).Should().BeGreaterThan(0);
    }

    [Fact]
    public void Odds_AllOutcomesSumToOne()
    {
        double total = 0;

        for (int n = 0; n <= 5; n++)
        {
            for (int s = 0; s <= 2; s++)
            {
                total += EuroMillionsOdds.Probability(n, s);
            }
        }

        total.Should().BeApproximately(1, 1e-9);
    }

    [Theory]
    [InlineData(11.0705, 5, 0.05)]
    [InlineData(18.307, 10, 0.05)]
    [InlineData(3.841, 1, 0.05)]
    [InlineData(0, 4, 1.0)]
    public void ChiSquare_UpperTail_MatchesKnownCriticalValues(double chi, int df, double expected) =>
        ChiSquare.UpperTail(chi, df).Should().BeApproximately(expected, 0.001);

    [Fact]
    public void Stats_UseStarsOnlyFromTheTwelveStarEra_AndNumbersFromAllDraws()
    {
        List<EuroMillionsDrawDto> draws =
        [
            new(new DateOnly(2015, 6, 5), [1, 2, 3, 4, 5], [1, 11]),
            new(new DateOnly(2020, 6, 5), [1, 6, 7, 8, 9], [2, 12])
        ];

        EuroMillionsStatsDto stats = EuroMillionsStats.Calculate(draws);

        stats.Draws.Should().Be(2);
        stats.Numbers.Single(n => n.Value == 1).Count.Should().Be(2);
        stats.StarDraws.Should().Be(1);
        stats.Stars.Single(s => s.Value == 1).Count.Should().Be(0);
        stats.Stars.Single(s => s.Value == 12).Count.Should().Be(1);
        stats.NumbersTest.Should().BeNull();
    }

    [Fact]
    public void Stats_OnSimulatedFairDraws_UsuallyLooksUniform()
    {
        Random random = new(42);
        List<EuroMillionsDrawDto> draws = Enumerable.Range(0, 1500)
            .Select(i =>
            {
                (int[] numbers, int[] stars) = EuroMillionsOdds.RandomTicket(random);
                return new EuroMillionsDrawDto(new DateOnly(2017, 1, 3).AddDays(i * 7), numbers, stars);
            })
            .ToList();

        EuroMillionsStatsDto stats = EuroMillionsStats.Calculate(draws);

        stats.NumbersTest!.PValue.Should().BeGreaterThan(0.001);
        stats.StarsTest!.PValue.Should().BeGreaterThan(0.001);
    }
}

public class BetCalculatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    private static Bet B(BetStatus status, double stake, double returned = 0, int daysAgo = 0, BetKind kind = BetKind.Sports) => new()
    {
        Status = status, Stake = stake, Returned = returned, PlacedAt = Now.AddDays(-daysAgo).AddMinutes(-daysAgo), Kind = kind
    };

    [Fact]
    public void Summarize_ComputesNetRoiAndMonthTotals()
    {
        List<Bet> bets = [B(BetStatus.Won, 10, 25), B(BetStatus.Lost, 10, daysAgo: 1), B(BetStatus.Void, 5, 5, daysAgo: 2), B(BetStatus.Pending, 20), B(BetStatus.Lost, 10, daysAgo: 40)];

        BetSummary summary = BetCalculator.Summarize(bets, Now, TimeZoneInfo.Utc);

        summary.Net.Should().BeApproximately(15 - 10 + 0 - 10, 1e-9);
        summary.Roi.Should().BeApproximately(-5 / 30.0, 1e-9);
        summary.Pending.Should().Be(1);
        summary.MonthStaked.Should().BeApproximately(40, 1e-9);
        summary.MonthNet.Should().BeApproximately(5, 1e-9);
    }

    [Fact]
    public void LosingStreak_CountsConsecutiveRecentLossesIgnoringPendingAndVoid()
    {
        List<Bet> bets = [B(BetStatus.Won, 10, 20, daysAgo: 5), B(BetStatus.Lost, 10, daysAgo: 3), B(BetStatus.Void, 10, 10, daysAgo: 2), B(BetStatus.Lost, 10, daysAgo: 1), B(BetStatus.Pending, 10)];

        BetCalculator.LosingStreak(bets).Should().Be(2);
    }

    [Fact]
    public void CanPlace_BlocksWhenTheStakeLimitWouldBeExceededOrTheLossLimitIsReached()
    {
        List<Bet> bets = [B(BetStatus.Lost, 30, daysAgo: 1), B(BetStatus.Pending, 15)];

        BetGuard.CanPlace(bets, new BetLimits(0, 50), 10, Now, TimeZoneInfo.Utc).Should().NotBeNull();
        BetGuard.CanPlace(bets, new BetLimits(0, 50), 5, Now, TimeZoneInfo.Utc).Should().BeNull();
        BetGuard.CanPlace(bets, new BetLimits(30, 0), 1, Now, TimeZoneInfo.Utc).Should().NotBeNull();
        BetGuard.CanPlace(bets, new BetLimits(0, 0), 1000, Now, TimeZoneInfo.Utc).Should().BeNull();
    }

    [Fact]
    public void CanPlace_LossLimitCountsPendingBetsAsPossibleLosses()
    {
        List<Bet> bets = [B(BetStatus.Pending, 20)];

        BetGuard.CanPlace(bets, new BetLimits(30, 0), 15, Now, TimeZoneInfo.Utc).Should().NotBeNull();
        BetGuard.CanPlace(bets, new BetLimits(30, 0), 10, Now, TimeZoneInfo.Utc).Should().BeNull();
    }

    [Fact]
    public void Warnings_AskForLimitsAndWarnAboutALosingStreak()
    {
        List<Bet> bets = [B(BetStatus.Lost, 1, daysAgo: 3), B(BetStatus.Lost, 1, daysAgo: 2), B(BetStatus.Lost, 1, daysAgo: 1)];

        IReadOnlyList<string> warnings = BetGuard.Warnings(bets, new BetLimits(0, 0), Now, TimeZoneInfo.Utc);

        warnings.Should().Contain(w => w.Contains("limites"));
        warnings.Should().Contain(w => w.Contains("perdas seguidas"));
    }

    [Fact]
    public void Settle_WonUsesOddsWhenNoAmountIsGiven_AndVoidReturnsTheStake()
    {
        Bet bet = new() { Stake = 10, Odds = 2.5 };

        BetValidator.Settle(bet, new SettleBetRequest(BetStatus.Won, null), out double won).Should().BeNull();
        won.Should().BeApproximately(25, 1e-9);
        BetValidator.Settle(bet, new SettleBetRequest(BetStatus.Void, null), out double voided).Should().BeNull();
        voided.Should().Be(10);
        BetValidator.Settle(new Bet { Stake = 10 }, new SettleBetRequest(BetStatus.Won, null), out _).Should().NotBeNull();
    }
}

public class BetsIntegrationTests
{
    private const string Password = "Str0ng!Passw0rd";

    private static async Task<HttpClient> SignIn(TraderFactory factory, string email, HttpClient? creator = null)
    {
        HttpClient client = factory.CreateClient();
        (await (creator ?? client).PostAsJsonAsync("/api/auth/register", new { email, password = Password })).EnsureSuccessStatusCode();
        string token = (await (await client.PostAsJsonAsync("/api/auth/login", new { email, password = Password })).Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("accessToken").GetString()!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    [Fact]
    public async Task Bets_AreBlockedByTheStakeLimit_AndSettleCorrectly_AndAreIsolatedPerUser()
    {
        await using TraderFactory factory = new();
        HttpClient owner = await SignIn(factory, "owner@example.com");
        HttpClient other = await SignIn(factory, "other@example.com", owner);

        (await owner.PutAsJsonAsync("/api/bets/limits", new BetLimits(0, 20))).StatusCode.Should().Be(HttpStatusCode.OK);
        BetDto first = (await (await owner.PostAsJsonAsync("/api/bets", new SaveBetRequest(null, BetKind.Sports, "Benfica ganha", "Betclic", 15, 2.0))).Content.ReadFromJsonAsync<BetDto>())!;
        (await owner.PostAsJsonAsync("/api/bets", new SaveBetRequest(null, BetKind.Sports, "Porto ganha", "Betclic", 10, 1.8))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        BetDto won = (await (await owner.PostAsJsonAsync($"/api/bets/{first.Id}/settle", new SettleBetRequest(BetStatus.Won, null))).Content.ReadFromJsonAsync<BetDto>())!;
        won.Net.Should().BeApproximately(15, 1e-9);

        BetsOverview overview = (await owner.GetFromJsonAsync<BetsOverview>("/api/bets"))!;
        overview.Bets.Should().HaveCount(1);
        overview.Summary.Net.Should().BeApproximately(15, 1e-9);

        (await other.GetFromJsonAsync<BetsOverview>("/api/bets"))!.Bets.Should().BeEmpty();
        (await other.PostAsJsonAsync($"/api/bets/{first.Id}/settle", new SettleBetRequest(BetStatus.Lost, null))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await other.DeleteAsync($"/api/bets/{first.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.DeleteAsync($"/api/bets/{first.Id}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        BetDto pending = (await (await owner.PostAsJsonAsync("/api/bets", new SaveBetRequest(null, BetKind.Other, "Engano", null, 2, null))).Content.ReadFromJsonAsync<BetDto>())!;
        (await owner.DeleteAsync($"/api/bets/{pending.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task EuroMillions_ImportStoresValidDrawsReportsBadLinesAndIgnoresDuplicates()
    {
        await using TraderFactory factory = new();
        HttpClient client = await SignIn(factory, "owner@example.com");
        const string text = "2024-04-02,5,12,23,34,45,3,9\n2024-04-05,1,2,3,4,5,1,2\n2024-04-03,1,2,3,4,5,1,2\n";

        DrawImportResult first = (await (await client.PostAsync("/api/euromillions/import", new StringContent(text, Encoding.UTF8, "text/plain"))).Content.ReadFromJsonAsync<DrawImportResult>())!;
        DrawImportResult second = (await (await client.PostAsync("/api/euromillions/import", new StringContent(text, Encoding.UTF8, "text/plain"))).Content.ReadFromJsonAsync<DrawImportResult>())!;

        first.Added.Should().Be(2);
        first.Errors.Should().ContainSingle();
        second.Added.Should().Be(0);
        second.Duplicates.Should().Be(2);
        (await client.GetFromJsonAsync<List<EuroMillionsDrawDto>>("/api/euromillions/draws"))!.Should().HaveCount(2);
        (await client.GetFromJsonAsync<EuroMillionsStatsDto>("/api/euromillions/stats"))!.Draws.Should().Be(2);
    }
}

public class FairnessTestCalibrationTests
{
    [Fact]
    public void CorrectedStatistic_OnFairEuroMillionsHistories_AveragesItsDegreesOfFreedom()
    {
        Random random = new(2026);
        List<double> numbers = [];
        List<double> stars = [];

        for (int history = 0; history < 150; history++)
        {
            List<EuroMillionsDrawDto> draws = Enumerable.Range(0, 600)
                .Select(i =>
                {
                    (int[] n, int[] s) = EuroMillionsOdds.RandomTicket(random);
                    return new EuroMillionsDrawDto(new DateOnly(2017, 1, 3).AddDays(i * 7), n, s);
                })
                .ToList();
            EuroMillionsStatsDto stats = EuroMillionsStats.Calculate(draws);
            numbers.Add(stats.NumbersTest!.ChiSquare);
            stars.Add(stats.StarsTest!.ChiSquare);
        }

        numbers.Average().Should().BeApproximately(49, 49 * 0.06);
        stars.Average().Should().BeApproximately(11, 11 * 0.08);
    }

    [Fact]
    public void CorrectedStatistic_OnFairEuroDreamsHistories_AveragesItsDegreesOfFreedom()
    {
        Random random = new(99);
        List<double> numbers = [];

        for (int history = 0; history < 150; history++)
        {
            List<EuroDreamsDrawDto> draws = Enumerable.Range(0, 400)
                .Select(i => new EuroDreamsDrawDto(new DateOnly(2024, 1, 1).AddDays(i * 7), Enumerable.Range(1, 40).OrderBy(_ => random.Next()).Take(6).Order().ToArray(), random.Next(1, 6)))
                .ToList();
            numbers.Add(EuroDreamsStats.Calculate(draws).NumbersTest!.ChiSquare);
        }

        numbers.Average().Should().BeApproximately(39, 39 * 0.06);
    }
}
