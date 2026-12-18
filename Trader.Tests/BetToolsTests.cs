using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Trader.Core.Bets;

namespace Trader.Tests;

public class BetLimitRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Apply_Decrease_IsImmediate_AndCancelsAnyPendingIncrease()
    {
        BetLimitsState state = new(30, 100, PendingLossLimit: 80, PendingEffectiveAt: Now.AddHours(5));

        (BetLimitsState next, bool delayed) = BetLimitRules.Apply(state, new BetLimits(20, 100), Now);

        delayed.Should().BeFalse();
        next.MonthlyLossLimit.Should().Be(20);
        next.PendingLossLimit.Should().BeNull();
        next.PendingEffectiveAt.Should().BeNull();
    }

    [Fact]
    public void Apply_Increase_WaitsTwentyFourHours_AndKeepsTheCurrentLimitUntilThen()
    {
        (BetLimitsState next, bool delayed) = BetLimitRules.Apply(new BetLimitsState(30, 100), new BetLimits(60, 100), Now);

        delayed.Should().BeTrue();
        next.MonthlyLossLimit.Should().Be(30);
        next.PendingLossLimit.Should().Be(60);
        next.PendingEffectiveAt.Should().Be(Now.AddHours(24));
        BetLimitRules.Normalize(next, Now.AddHours(23)).MonthlyLossLimit.Should().Be(30);
        BetLimitRules.Normalize(next, Now.AddHours(25)).MonthlyLossLimit.Should().Be(60);
    }

    [Fact]
    public void Apply_SwitchingALimitOff_CountsAsAnIncrease_AndSettingOneFromOffIsImmediate()
    {
        BetLimitRules.Apply(new BetLimitsState(30, 0), new BetLimits(0, 0), Now).Delayed.Should().BeTrue();
        (BetLimitsState set, bool delayed) = BetLimitRules.Apply(new BetLimitsState(0, 0), new BetLimits(50, 0), Now);

        delayed.Should().BeFalse();
        set.MonthlyLossLimit.Should().Be(50);
    }

    [Fact]
    public void Apply_RepeatingTheSameIncrease_DoesNotRestartTheClock()
    {
        (BetLimitsState first, _) = BetLimitRules.Apply(new BetLimitsState(30, 0), new BetLimits(60, 0), Now);

        (BetLimitsState again, _) = BetLimitRules.Apply(first, new BetLimits(60, 0), Now.AddHours(10));

        again.PendingEffectiveAt.Should().Be(first.PendingEffectiveAt);
    }

    [Fact]
    public void Pause_CanBeExtendedButNeverShortened_AndHasAMaximum()
    {
        BetLimitRules.ExtendPause(new BetLimitsState(), Now.AddDays(7), Now, out BetLimitsState paused).Should().BeNull();
        BetLimitRules.ExtendPause(paused, Now.AddDays(3), Now, out _).Should().NotBeNull();
        BetLimitRules.ExtendPause(paused, Now.AddDays(30), Now, out BetLimitsState longer).Should().BeNull();
        longer.PausedUntil.Should().Be(Now.AddDays(30));
        BetLimitRules.ExtendPause(new BetLimitsState(), Now.AddDays(400), Now, out _).Should().NotBeNull();
        BetLimitRules.ExtendPause(new BetLimitsState(), Now.AddDays(-1), Now, out _).Should().NotBeNull();
    }

    [Fact]
    public void CanPlace_WhilePaused_IsBlocked()
    {
        BetGuard.CanPlace([], new BetLimits(0, 0), 1, Now, TimeZoneInfo.Utc, Now.AddDays(1)).Should().Contain("pausa");
        BetGuard.CanPlace([], new BetLimits(0, 0), 1, Now, TimeZoneInfo.Utc, Now.AddDays(-1)).Should().BeNull();
    }

    [Fact]
    public void LimitsState_ReadsTheOldSavedShape()
    {
        BetLimitsState state = JsonSerializer.Deserialize<BetLimitsState>("""{"monthlyLossLimit":30,"monthlyStakeLimit":0}""", new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

        state.MonthlyLossLimit.Should().Be(30);
        state.PausedUntil.Should().BeNull();
        state.PendingEffectiveAt.Should().BeNull();
    }
}

public class BetChasingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    private static Bet Lost(int minutesAgo, double stake = 10) => new()
    {
        Status = BetStatus.Lost, Stake = stake, PlacedAt = Now.AddMinutes(-minutesAgo - 30), SettledAt = Now.AddMinutes(-minutesAgo)
    };

    [Fact]
    public void Warns_WhenTheLastLossWasSettledWithinAnHour_AndNotAfter()
    {
        BetGuard.ChasingWarnings([Lost(20)], Now).Should().ContainSingle().Which.Should().Contain("20 min");
        BetGuard.ChasingWarnings([Lost(61)], Now).Should().BeEmpty();
    }

    [Fact]
    public void Warns_WhenTheStakeMoreThanDoublesAfterALoss()
    {
        List<Bet> bets = Enumerable.Range(1, 5).Select(i => new Bet { Status = BetStatus.Won, Stake = 10, Returned = 20, PlacedAt = Now.AddDays(-10 - i), SettledAt = Now.AddDays(-10 - i) }).ToList();
        bets.Add(Lost(60 * 5));
        bets.Add(new Bet { Status = BetStatus.Pending, Stake = 25, PlacedAt = Now.AddMinutes(-30) });

        BetGuard.ChasingWarnings(bets, Now).Should().Contain(w => w.Contains("dobro"));
        bets[^1].Stake = 15;
        BetGuard.ChasingWarnings(bets, Now).Should().NotContain(w => w.Contains("dobro"));
    }
}

public class OddsToolsTests
{
    [Fact]
    public void Market_ComputesOverroundAndFairProbabilitiesForAThreeWayMarket()
    {
        OddsMarket market = OddsMath.Market([2.10, 3.40, 3.60])!;

        market.Overround.Should().BeApproximately(1 / 2.10 + 1 / 3.40 + 1 / 3.60 - 1, 1e-9);
        market.Lines.Sum(l => l.FairProbability).Should().BeApproximately(1, 1e-9);
        market.Lines[0].FairOdds.Should().BeGreaterThan(2.10);
        OddsMath.Market([2.0, 2.0])!.Overround.Should().BeApproximately(0, 1e-9);
        OddsMath.Market([1.0, 2.0]).Should().BeNull();
        OddsMath.Market([2.0]).Should().BeNull();
    }

    [Fact]
    public void Suggest_NegativeEv_SuggestsNothing_AndPositiveEvUsesQuarterKellyWithACap()
    {
        StakeAdvisor.Suggest(1000, 2.0, 0.45, null, null).Stake.Should().Be(0);

        StakeAdvice advice = StakeAdvisor.Suggest(1000, 2.0, 0.55, null, null);
        advice.Ev.Should().BeApproximately(0.10, 1e-9);
        advice.FullKelly.Should().BeApproximately(0.10, 1e-9);
        advice.Stake.Should().BeApproximately(20, 1e-9);
        StakeAdvisor.Suggest(1000, 2.0, 0.90, null, null).Stake.Should().BeApproximately(20, 1e-9);
    }

    [Fact]
    public void Suggest_NeverExceedsWhatTheMonthlyLimitsStillAllow()
    {
        StakeAdvisor.Suggest(1000, 2.0, 0.55, 12, null).Stake.Should().BeApproximately(12, 1e-9);
        StakeAdvisor.Suggest(1000, 2.0, 0.55, null, 7.5).Stake.Should().BeApproximately(7.5, 1e-9);
        StakeAdvisor.Suggest(1000, 2.0, 0.55, 0, null).Stake.Should().Be(0);
        StakeAdvisor.Suggest(0, 2.0, 0.55, null, null).Stake.Should().Be(0);
    }
}

public class BetStatisticsTests
{
    private static Bet Settled(BetStatus status, double stake, double odds, double? closing = null) => new()
    {
        Status = status, Stake = stake, Odds = odds, ClosingOdds = closing, Returned = status == BetStatus.Won ? stake * odds : 0
    };

    [Fact]
    public void Track_WithFewBets_SaysItIsMostlyLuck()
    {
        BetTrackRecord track = BetStatistics.Track([Settled(BetStatus.Won, 10, 2), Settled(BetStatus.Lost, 10, 2)]);

        track.Settled.Should().Be(2);
        track.Roi.Should().BeApproximately(0, 1e-9);
        track.Reading.Should().Contain("sorte");
    }

    [Fact]
    public void Track_WithManyBets_GivesAnIntervalAndHowManyBetsAreNeeded()
    {
        Random random = new(7);
        List<Bet> bets = Enumerable.Range(0, 400).Select(_ => Settled(random.NextDouble() < 0.47 ? BetStatus.Won : BetStatus.Lost, 10, 2.0)).ToList();

        BetTrackRecord track = BetStatistics.Track(bets);

        track.RoiLow.Should().BeLessThan(track.Roi!.Value);
        track.RoiHigh.Should().BeGreaterThan(track.Roi.Value);
        track.BetsNeeded.Should().BeGreaterThan(1000);
        track.AverageOdds.Should().BeApproximately(2.0, 1e-9);
        track.Reading.Should().Contain("apostas como as tuas");
    }

    [Fact]
    public void Track_Clv_UsesOnlyBetsWithBothOdds()
    {
        BetTrackRecord track = BetStatistics.Track([Settled(BetStatus.Won, 10, 2.2, 2.0), Settled(BetStatus.Lost, 10, 1.8, 2.0), Settled(BetStatus.Lost, 10, 2.0)]);

        track.ClvCount.Should().Be(2);
        track.AverageClv.Should().BeApproximately((0.1 - 0.1) / 2, 1e-9);
        track.ClvPositiveShare.Should().BeApproximately(0.5, 1e-9);
    }
}

public class BetToolsIntegrationTests
{
    private const string Password = "Str0ng!Passw0rd";

    private static async Task<HttpClient> SignIn(TraderFactory factory)
    {
        HttpClient client = factory.CreateClient();
        (await client.PostAsJsonAsync("/api/auth/register", new { email = "owner@example.com", password = Password })).EnsureSuccessStatusCode();
        string token = (await (await client.PostAsJsonAsync("/api/auth/login", new { email = "owner@example.com", password = Password })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    [Fact]
    public async Task Limits_IncreasesArePendingAndPauseBlocksNewBets()
    {
        await using TraderFactory factory = new();
        HttpClient client = await SignIn(factory);

        (await client.PutAsJsonAsync("/api/bets/limits", new BetLimits(30, 100))).EnsureSuccessStatusCode();
        LimitsSaveResult raise = (await (await client.PutAsJsonAsync("/api/bets/limits", new BetLimits(80, 100))).Content.ReadFromJsonAsync<LimitsSaveResult>())!;
        raise.Delayed.Should().BeTrue();

        BetsOverview overview = (await client.GetFromJsonAsync<BetsOverview>("/api/bets"))!;
        overview.Limits.MonthlyLossLimit.Should().Be(30);
        overview.Limits.PendingLossLimit.Should().Be(80);

        (await client.PostAsJsonAsync("/api/bets/pause", new PauseRequest(DateTimeOffset.UtcNow.AddDays(2)))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await client.PostAsJsonAsync("/api/bets/pause", new PauseRequest(DateTimeOffset.UtcNow.AddDays(1)))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.PostAsJsonAsync("/api/bets", new SaveBetRequest(null, BetKind.Sports, "Jogo", "Betclic", 5, 2.0))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.GetFromJsonAsync<BetsOverview>("/api/bets"))!.BlockedReason.Should().Contain("pausa");
    }

    [Fact]
    public async Task Transfers_FeedTheCashSummary_AndClosingOddsFeedTheClv()
    {
        await using TraderFactory factory = new();
        HttpClient client = await SignIn(factory);

        (await client.PostAsJsonAsync("/api/bets/transfers", new SaveTransferRequest(null, "Betclic", TransferDirection.Deposit, 50, null))).EnsureSuccessStatusCode();
        TransferDto withdrawal = (await (await client.PostAsJsonAsync("/api/bets/transfers", new SaveTransferRequest(null, "Betclic", TransferDirection.Withdrawal, 20, "ganho"))).Content.ReadFromJsonAsync<TransferDto>())!;
        BetDto bet = (await (await client.PostAsJsonAsync("/api/bets", new SaveBetRequest(null, BetKind.Sports, "Jogo", "Betclic", 10, 2.2))).Content.ReadFromJsonAsync<BetDto>())!;
        (await client.PostAsJsonAsync($"/api/bets/{bet.Id}/closing", new ClosingOddsRequest(2.0))).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync($"/api/bets/{bet.Id}/settle", new SettleBetRequest(BetStatus.Lost, null))).EnsureSuccessStatusCode();

        BetsOverview overview = (await client.GetFromJsonAsync<BetsOverview>("/api/bets"))!;

        overview.Cash.Deposited.Should().Be(50);
        overview.Cash.NetCash.Should().Be(-30);
        overview.Cash.EstimatedBalance.Should().BeApproximately(50 - 20 - 10, 1e-9);
        overview.Track.ClvCount.Should().Be(1);
        overview.Track.AverageClv.Should().BeApproximately(0.1, 1e-9);
        (await client.PostAsJsonAsync($"/api/bets/{bet.Id}/closing", new ClosingOddsRequest(0.5))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.DeleteAsync($"/api/bets/transfers/{withdrawal.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }
}

public class BankrollSimulatorTests
{
    [Fact]
    public void Run_IsDeterministicForASeed_AndFairBetsKeepTheMedianNearTheStart()
    {
        SimulationInput input = new(1000, 2, 2.0, 0.5, 200, 3000, 11);

        SimulationResult a = BankrollSimulator.Run(input);
        SimulationResult b = BankrollSimulator.Run(input);

        a.MedianFinal.Should().Be(b.MedianFinal);
        a.MedianFinal.Should().BeInRange(750, 1100);
        a.P10Final.Should().BeLessThan(a.MedianFinal);
        a.P90Final.Should().BeGreaterThan(a.MedianFinal);
        a.Steps[0].Should().Be(0);
        a.Steps[^1].Should().Be(200);
        a.MedianPath[0].Should().Be(1000);
    }

    [Fact]
    public void Run_WithAHouseEdge_LosesMoreOftenAndRuinGrowsWithBiggerStakes()
    {
        SimulationResult small = BankrollSimulator.Run(new SimulationInput(1000, 1, 1.9, 0.5, 300, 2000, 3));
        SimulationResult big = BankrollSimulator.Run(new SimulationInput(1000, 10, 1.9, 0.5, 300, 2000, 3));

        small.ChanceOfLoss.Should().BeGreaterThan(0.5);
        big.ChanceOfRuin.Should().BeGreaterThan(small.ChanceOfRuin);
        big.P95MaxDrawdown.Should().BeGreaterThan(small.P95MaxDrawdown);
    }

    [Fact]
    public void Validate_RejectsNonsenseInputs()
    {
        BankrollSimulator.Validate(new SimulationInput(1000, 2, 2.0, 0.5, 100)).Should().BeNull();
        BankrollSimulator.Validate(new SimulationInput(0, 2, 2.0, 0.5, 100)).Should().NotBeNull();
        BankrollSimulator.Validate(new SimulationInput(1000, 2, 1.0, 0.5, 100)).Should().NotBeNull();
        BankrollSimulator.Validate(new SimulationInput(1000, 2, 2.0, 1.0, 100)).Should().NotBeNull();
        BankrollSimulator.Validate(new SimulationInput(1000, 2, 2.0, 0.5, 100000)).Should().NotBeNull();
    }
}

public class BetBreakdownTests
{
    private static Bet B(string platform, BetKind kind, BetStatus status, double stake, double odds, int copies = 1) => new()
    {
        Platform = platform, Kind = kind, Status = status, Stake = stake, Odds = odds, Returned = status == BetStatus.Won ? stake * odds : 0
    };

    [Fact]
    public void Calculate_GroupsSettledBetsAndFlagsSmallSamplesWithoutRankingThemFirst()
    {
        List<Bet> bets = [];
        bets.AddRange(Enumerable.Range(0, 25).Select(i => B("Betclic", BetKind.Sports, i % 2 == 0 ? BetStatus.Won : BetStatus.Lost, 10, 1.9)));
        bets.AddRange(Enumerable.Range(0, 3).Select(_ => B("Solverde", BetKind.Sports, BetStatus.Lost, 10, 3.5)));
        bets.Add(B("Betclic", BetKind.Sports, BetStatus.Pending, 10, 2));

        BetBreakdown breakdown = BetBreakdownCalculator.Calculate(bets);

        breakdown.ByPlatform.Should().HaveCount(2);
        breakdown.ByPlatform[0].Group.Should().Be("Betclic");
        breakdown.ByPlatform[0].Count.Should().Be(25);
        breakdown.ByPlatform[0].SmallSample.Should().BeFalse();
        breakdown.ByPlatform[1].Group.Should().Be("Solverde");
        breakdown.ByPlatform[1].SmallSample.Should().BeTrue();
        breakdown.ByOdds.Select(r => r.Group).Should().Contain("1,50 a 1,99").And.Contain("3,00 ou mais");
    }

    [Theory]
    [InlineData(null, "Sem odds")]
    [InlineData(1.2, "Até 1,50")]
    [InlineData(1.5, "1,50 a 1,99")]
    [InlineData(2.0, "2,00 a 2,99")]
    [InlineData(5.0, "3,00 ou mais")]
    public void OddsBand_UsesTheDocumentedBoundaries(double? odds, string expected) =>
        BetBreakdownCalculator.OddsBand(odds).Should().Be(expected);
}

public class BetReminderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

    private static Bet B(long id, BetStatus status, int hoursAgo, string description = "Jogo") => new() { Id = id, Status = status, PlacedAt = Now.AddHours(-hoursAgo), Description = description, Stake = 5 };

    [Fact]
    public void Due_OnlyPendingBetsOlderThanTwoDays_AndOnlyOncePerBet()
    {
        List<Bet> bets = [B(1, BetStatus.Pending, 49), B(2, BetStatus.Pending, 47), B(3, BetStatus.Won, 100), B(4, BetStatus.Pending, 100)];

        IReadOnlyList<Trader.Core.Alerts.Alert> due = BetReminders.Due("u", bets, new HashSet<string> { "Aposta por resolver #4" }, Now);

        due.Should().ContainSingle();
        due[0].Title.Should().Be("Aposta por resolver #1");
        due[0].Kind.Should().Be(Trader.Core.Alerts.AlertKind.BetReminder);
        due[0].UserId.Should().Be("u");
        due[0].Message.Should().Contain("2 dias");
    }

    [Fact]
    public void Due_TruncatesLongDescriptionsToFitTheAlertColumn()
    {
        IReadOnlyList<Trader.Core.Alerts.Alert> due = BetReminders.Due("u", [B(9, BetStatus.Pending, 72, new string('x', 200))], new HashSet<string>(), Now);

        due[0].Message.Length.Should().BeLessThan(256);
    }

    [Fact]
    public void BetReminders_AreTreatedAsTheUsersOwnAlerts() =>
        Trader.Core.Alerts.NtfyRouting.IsOwn(Trader.Core.Alerts.AlertKind.BetReminder).Should().BeTrue();
}
