using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FluentAssertions;
using Trader.Core.Accounts;
using Trader.Core.Journal;
using Trader.Core.LongTerm;
using Trader.Core.Models;
using Trader.Core.TradingSystem;

namespace Trader.Tests;

public class CoreMathTests
{
    private static JournalTradeDto Buy(string symbol, double qty, double price, double fx = 1, double fees = 0, TradeStatus status = TradeStatus.Open) => new(
        1, symbol, symbol, TradeDirection.Buy, DateTimeOffset.UtcNow.AddDays(-10), price, qty, null, null, fx, fees, "Trading 212", string.Empty, null, status,
        null, null, null, null, null, null, null);

    private static readonly CorePlan Plan = new(100, [new CoreTarget("AAA", 70), new CoreTarget("BBB", 30)]);

    [Fact]
    public void Holdings_GroupsOpenBuysBySymbolAndSumsCostWithFees()
    {
        IReadOnlyList<CoreHolding> holdings = CoreMath.Holdings([Buy("AAA", 2, 100, fees: 1), Buy("AAA", 1, 110), Buy("BBB", 5, 20), Buy("CCC", 1, 10, status: TradeStatus.Closed)]);

        holdings.Should().HaveCount(2);
        CoreHolding aaa = holdings.Single(h => h.Symbol == "AAA");
        aaa.Quantity.Should().Be(3);
        aaa.Cost.Should().BeApproximately(311, 1e-9);
    }

    [Fact]
    public void Suggest_WithNothingHeld_SplitsTheContributionByTargetPercent()
    {
        IReadOnlyList<CoreBuyLine> lines = CoreMath.Suggest(Plan, new Dictionary<string, double>(), new Dictionary<string, double?> { ["AAA"] = 10, ["BBB"] = 20 }, 100);

        lines.Single(l => l.Symbol == "AAA").Amount.Should().Be(70);
        lines.Single(l => l.Symbol == "BBB").Amount.Should().Be(30);
        lines.Single(l => l.Symbol == "AAA").Quantity.Should().Be(7);
        lines.Single(l => l.Symbol == "BBB").Quantity.Should().Be(1.5);
    }

    [Fact]
    public void Suggest_WhenOneTargetIsOverweight_BuysOnlyTheUnderweightOne_AndNeverSells()
    {
        IReadOnlyList<CoreBuyLine> lines = CoreMath.Suggest(Plan, new Dictionary<string, double> { ["AAA"] = 900, ["BBB"] = 100 }, new Dictionary<string, double?>(), 100);

        lines.Single(l => l.Symbol == "AAA").Amount.Should().Be(0);
        lines.Single(l => l.Symbol == "BBB").Amount.Should().Be(100);
        lines.Sum(l => l.Amount).Should().Be(100);
    }

    [Fact]
    public void Suggest_WithoutAPrice_ReturnsTheAmountButNoQuantity()
    {
        IReadOnlyList<CoreBuyLine> lines = CoreMath.Suggest(Plan, new Dictionary<string, double>(), new Dictionary<string, double?> { ["AAA"] = null }, 100);

        lines.Single(l => l.Symbol == "AAA").Amount.Should().Be(70);
        lines.Single(l => l.Symbol == "AAA").Quantity.Should().BeNull();
    }

    [Fact]
    public void Suggest_WithZeroContribution_BuysNothing() =>
        CoreMath.Suggest(Plan, new Dictionary<string, double>(), new Dictionary<string, double?>(), 0).Should().OnlyContain(l => l.Amount == 0);

    [Fact]
    public void Validate_RejectsBadPercentsDuplicatesAndNegativeContribution()
    {
        CorePlanValidator.Validate(new CorePlan(-1, [])).Should().NotBeEmpty();
        CorePlanValidator.Validate(new CorePlan(10, [new CoreTarget("A", 60), new CoreTarget("B", 30)])).Should().NotBeEmpty();
        CorePlanValidator.Validate(new CorePlan(10, [new CoreTarget("A", 50), new CoreTarget("a", 50)])).Should().NotBeEmpty();
        CorePlanValidator.Validate(new CorePlan(10, [new CoreTarget("VWCE.DE", 100)])).Should().BeEmpty();
    }
}

public class CoreIntegrationTests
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
    public async Task Plan_RoundTripsAndIsPerUser()
    {
        await using TraderFactory factory = new();
        HttpClient owner = await SignIn(factory, "owner@example.com");
        HttpClient other = await SignIn(factory, "other@example.com", owner);

        (await owner.GetFromJsonAsync<CorePlan>("/api/core/plan"))!.Targets.Should().BeEmpty();
        (await owner.PutAsJsonAsync("/api/core/plan", new CorePlan(100, [new CoreTarget("vwce.de", 100)]))).StatusCode.Should().Be(HttpStatusCode.NoContent);

        CorePlan saved = (await owner.GetFromJsonAsync<CorePlan>("/api/core/plan"))!;
        saved.MonthlyContribution.Should().Be(100);
        saved.Targets.Single().Symbol.Should().Be("VWCE.DE");
        (await other.GetFromJsonAsync<CorePlan>("/api/core/plan"))!.Targets.Should().BeEmpty();
        (await owner.PutAsJsonAsync("/api/core/plan", new CorePlan(100, [new CoreTarget("A", 50)]))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task LongTermAccountTrades_DoNotCountInTheSystemStatus()
    {
        await using TraderFactory factory = new();
        HttpClient client = await SignIn(factory, "owner@example.com");
        (await client.PutAsJsonAsync("/api/system-trading/plan", new SavePlanRequest(SuggestedPlan.Rules, SuggestedPlan.Description, "x", null))).EnsureSuccessStatusCode();
        TradingAccountDto longTerm = (await (await client.PostAsJsonAsync("/api/accounts", new SaveTradingAccountRequest("Trading 212", "Trading 212", AccountPurpose.LongTerm, false, "EUR", 400))).Content.ReadFromJsonAsync<TradingAccountDto>())!;

        for (int i = 0; i < 4; i++)
        {
            OpenTradeRequest buy = new("VWCE.DE", TradeDirection.Buy, DateTimeOffset.UtcNow.AddMinutes(-5), 100, 1, null, null, 1, 0, "Trading 212", string.Empty, null, longTerm.Id);
            (await client.PostAsJsonAsync("/api/journal/trades", buy)).EnsureSuccessStatusCode();
        }

        SystemStatus status = (await client.GetFromJsonAsync<SystemStatus>("/api/system-trading/status"))!;

        status.OpenPositions.Should().Be(0);
        status.TradesToday.Should().Be(0);
        status.CanTrade.Should().BeTrue();
    }
}
