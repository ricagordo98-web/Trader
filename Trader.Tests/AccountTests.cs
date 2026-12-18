using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FluentAssertions;
using Trader.Core.Accounts;
using Trader.Core.Journal;
using Trader.Core.Models;
using Trader.Core.TradingSystem;

namespace Trader.Tests;

public class AccountCalculatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 15, 0, 0, TimeSpan.Zero);

    private static JournalTradeDto Trade(long? accountId, TradeStatus status, double? netPnl = null, double? r = null, DateTimeOffset? exit = null) => new(
        1, "AAPL", "Apple", TradeDirection.Buy, Now.AddDays(-3), 100, 1, 98, 104, 1, 0, "XTB", string.Empty, null, status,
        exit, status == TradeStatus.Closed ? 101 : null, 2, netPnl, r, null, null, AccountId: accountId);

    [Fact]
    public void Summarize_CountsOnlyTheAccountsTradesAndAddsRealizedPnlToTheBalance()
    {
        TradingAccount account = new() { Id = 7, StartingCapital = 100 };
        JournalTradeDto[] trades =
        [
            Trade(7, TradeStatus.Closed, 12, 1.2, Now.AddDays(-2)),
            Trade(7, TradeStatus.Closed, -5, -0.5, Now.AddHours(-1)),
            Trade(7, TradeStatus.Open),
            Trade(8, TradeStatus.Closed, 1000, 5, Now.AddHours(-1)),
            Trade(null, TradeStatus.Closed, 50, 1, Now.AddHours(-1))
        ];

        AccountSummary summary = AccountCalculator.Summarize(account, trades, Now, TimeZoneInfo.Utc);

        summary.Balance.Should().BeApproximately(107, 1e-9);
        summary.RealizedPnl.Should().BeApproximately(7, 1e-9);
        summary.TodayPnl.Should().BeApproximately(-5, 1e-9);
        summary.OpenTrades.Should().Be(1);
        summary.ClosedTrades.Should().Be(2);
        summary.AverageR.Should().BeApproximately(0.35, 1e-9);
    }

    [Fact]
    public void Summarize_WithoutTrades_ReturnsTheStartingCapitalAndNoAverage()
    {
        AccountSummary summary = AccountCalculator.Summarize(new TradingAccount { Id = 1, StartingCapital = 400 }, [], Now, TimeZoneInfo.Utc);

        summary.Balance.Should().Be(400);
        summary.AverageR.Should().BeNull();
    }
}

public class AccountRulesTests
{
    [Theory]
    [InlineData(SystemPhase.Paper, true, true)]
    [InlineData(SystemPhase.Paper, false, false)]
    [InlineData(SystemPhase.SmallReal, false, true)]
    [InlineData(SystemPhase.Full, true, true)]
    public void IsAllowed_InPaperPhase_OnlyAcceptsDemoAccounts(SystemPhase phase, bool isDemo, bool expected) =>
        AccountRules.IsAllowed(new TradingAccount { IsDemo = isDemo }, phase).Should().Be(expected);

    [Fact]
    public void IsAllowed_ArchivedAccount_IsRefused() =>
        AccountRules.IsAllowed(new TradingAccount { IsDemo = true, Archived = true }, SystemPhase.Full).Should().BeFalse();

    [Fact]
    public void Validate_RejectsMissingNameNegativeCapitalAndBadCurrency()
    {
        IReadOnlyList<string> errors = TradingAccountValidator.Validate(new SaveTradingAccountRequest(" ", "XTB", AccountPurpose.Swing, false, "E", -1));

        errors.Should().HaveCount(3);
    }

    [Fact]
    public void Validate_SuggestedAccounts_AreValid() =>
        AccountRules.Suggested.Should().AllSatisfy(r => TradingAccountValidator.Validate(r).Should().BeEmpty());
}

public class SuggestedPlanTests
{
    [Fact]
    public void Rules_AreValidAndCautious()
    {
        TradingRules rules = SuggestedPlan.Rules;

        rules.RiskPercent.Should().Be(1);
        rules.MaxDailyLossPercent.Should().BeLessThan(rules.MaxWeeklyLossPercent);
        rules.AllowedAssetClasses.Should().BeEquivalentTo([AssetClass.Stock, AssetClass.Etf]);
        SuggestedPlan.Description.Length.Should().BeLessThan(4000);
    }

    [Fact]
    public async Task SavePlan_WithSuggestedRules_RoundTripsThroughTheApi()
    {
        await using TraderFactory factory = new();
        HttpClient client = await SignIn(factory, "owner@example.com");

        (await client.PutAsJsonAsync("/api/system-trading/plan", new SavePlanRequest(SuggestedPlan.Rules, SuggestedPlan.Description, "Plano sugerido inicial", null))).StatusCode.Should().Be(HttpStatusCode.NoContent);

        TradingPlanDto plan = (await client.GetFromJsonAsync<TradingPlanDto>("/api/system-trading/plan"))!;
        plan.Exists.Should().BeTrue();
        plan.Rules.MaxTradesPerDay.Should().Be(2);
        plan.Rules.AllowedAssetClasses.Should().BeEquivalentTo([AssetClass.Stock, AssetClass.Etf]);
    }

    [Fact]
    public async Task SuggestedPlan_WithoutAnySetup_StillLetsADemoSystemTradeInsideTheRules()
    {
        await using TraderFactory factory = new();
        HttpClient client = await SignIn(factory, "owner@example.com");
        (await client.PutAsJsonAsync("/api/system-trading/plan", new SavePlanRequest(SuggestedPlan.Rules, SuggestedPlan.Description, "Plano sugerido inicial", null))).EnsureSuccessStatusCode();
        TradingAccountDto demo = (await (await client.PostAsJsonAsync("/api/accounts", new SaveTradingAccountRequest("XTB Demo", "XTB", AccountPurpose.Intraday, true, "EUR", 10_000))).Content.ReadFromJsonAsync<TradingAccountDto>())!;
        OpenTradeRequest trade = new("AAPL", TradeDirection.Buy, DateTimeOffset.UtcNow.AddMinutes(-5), 100, 1, 98, 106, 1, 0, "XTB", string.Empty, null, demo.Id);

        HttpResponseMessage response = await client.PostAsJsonAsync("/api/system-trading/trades", new SystemTradeRequest(trade, null, SuggestedPlan.Rules.Checklist, null, null, null));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        SystemTradeResult result = (await response.Content.ReadFromJsonAsync<SystemTradeResult>())!;
        result.Trade!.AccountId.Should().Be(demo.Id);
        TradeRecordDto record = (await client.GetFromJsonAsync<TradeRecordDto>($"/api/system-trading/records/{result.Trade.Id}"))!;
        record.RuleBreaks.Should().Be(0);
    }

    private static async Task<HttpClient> SignIn(TraderFactory factory, string email)
    {
        HttpClient client = factory.CreateClient();
        (await client.PostAsJsonAsync("/api/auth/register", new { email, password = "Str0ng!Passw0rd" })).EnsureSuccessStatusCode();
        string token = (await (await client.PostAsJsonAsync("/api/auth/login", new { email, password = "Str0ng!Passw0rd" })).Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("accessToken").GetString()!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }
}

public class AccountIntegrationTests
{
    private const string Password = "Str0ng!Passw0rd";

    private sealed record Tokens(string AccessToken);

    private static async Task<HttpClient> SignIn(TraderFactory factory, string email, HttpClient? creator = null)
    {
        HttpClient client = factory.CreateClient();
        (await (creator ?? client).PostAsJsonAsync("/api/auth/register", new { email, password = Password })).EnsureSuccessStatusCode();
        Tokens tokens = (await (await client.PostAsJsonAsync("/api/auth/login", new { email, password = Password })).Content.ReadFromJsonAsync<Tokens>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        return client;
    }

    private static OpenTradeRequest Open(long? accountId, string platform = "Outra") =>
        new("AAPL", TradeDirection.Buy, DateTimeOffset.UtcNow.AddMinutes(-5), 100, 1, 98, 106, 1, 0, platform, string.Empty, null, accountId);

    [Fact]
    public async Task Suggested_CreatesThreeAccountsOnlyOnce()
    {
        await using TraderFactory factory = new();
        HttpClient client = await SignIn(factory, "owner@example.com");

        List<TradingAccountDto> first = (await (await client.PostAsync("/api/accounts/suggested", null)).Content.ReadFromJsonAsync<List<TradingAccountDto>>())!;
        List<TradingAccountDto> second = (await (await client.PostAsync("/api/accounts/suggested", null)).Content.ReadFromJsonAsync<List<TradingAccountDto>>())!;

        first.Should().HaveCount(3);
        second.Select(a => a.Id).Should().BeEquivalentTo(first.Select(a => a.Id));
        first.Should().ContainSingle(a => a.IsDemo && a.Purpose == AccountPurpose.Intraday);
    }

    [Fact]
    public async Task OpenTrade_WithAccount_UsesTheAccountPlatformAndShowsInTheSummary()
    {
        await using TraderFactory factory = new();
        HttpClient client = await SignIn(factory, "owner@example.com");
        TradingAccountDto account = (await (await client.PostAsJsonAsync("/api/accounts", new SaveTradingAccountRequest("Swing XTB", "XTB", AccountPurpose.Swing, false, "eur", 100))).Content.ReadFromJsonAsync<TradingAccountDto>())!;

        HttpResponseMessage opened = await client.PostAsJsonAsync("/api/journal/trades", Open(account.Id));
        JournalTradeDto trade = (await opened.Content.ReadFromJsonAsync<JournalTradeDto>())!;

        trade.AccountId.Should().Be(account.Id);
        trade.Platform.Should().Be("XTB");
        account.Currency.Should().Be("EUR");

        List<TradingAccountDto> accounts = (await client.GetFromJsonAsync<List<TradingAccountDto>>("/api/accounts"))!;
        accounts.Single().Summary.OpenTrades.Should().Be(1);
    }

    [Fact]
    public async Task OpenTrade_WithAnotherUsersAccount_IsRejected()
    {
        await using TraderFactory factory = new();
        HttpClient owner = await SignIn(factory, "owner@example.com");
        HttpClient other = await SignIn(factory, "other@example.com", creator: owner);
        TradingAccountDto account = (await (await owner.PostAsJsonAsync("/api/accounts", new SaveTradingAccountRequest("XTB", "XTB", AccountPurpose.Swing, false, "EUR", 100))).Content.ReadFromJsonAsync<TradingAccountDto>())!;

        (await other.PostAsJsonAsync("/api/journal/trades", Open(account.Id))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await other.PutAsJsonAsync($"/api/accounts/{account.Id}", new SaveTradingAccountRequest("x", "y", AccountPurpose.Swing, false, "EUR", 1))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task SetAccount_AssignsAndClearsTheTradesAccount()
    {
        await using TraderFactory factory = new();
        HttpClient client = await SignIn(factory, "owner@example.com");
        TradingAccountDto account = (await (await client.PostAsJsonAsync("/api/accounts", new SaveTradingAccountRequest("T212", "Trading 212", AccountPurpose.LongTerm, false, "EUR", 400))).Content.ReadFromJsonAsync<TradingAccountDto>())!;
        JournalTradeDto trade = (await (await client.PostAsJsonAsync("/api/journal/trades", Open(null, "Papel"))).Content.ReadFromJsonAsync<JournalTradeDto>())!;
        trade.AccountId.Should().BeNull();

        JournalTradeDto assigned = (await (await client.PutAsJsonAsync($"/api/journal/trades/{trade.Id}/account", new TradeAccountRequest(account.Id))).Content.ReadFromJsonAsync<JournalTradeDto>())!;
        assigned.AccountId.Should().Be(account.Id);
        assigned.Platform.Should().Be("Trading 212");

        JournalTradeDto cleared = (await (await client.PutAsJsonAsync($"/api/journal/trades/{trade.Id}/account", new TradeAccountRequest(null))).Content.ReadFromJsonAsync<JournalTradeDto>())!;
        cleared.AccountId.Should().BeNull();
    }

    [Fact]
    public async Task Archive_HidesTheAccountAndBlocksNewTrades()
    {
        await using TraderFactory factory = new();
        HttpClient client = await SignIn(factory, "owner@example.com");
        TradingAccountDto account = (await (await client.PostAsJsonAsync("/api/accounts", new SaveTradingAccountRequest("XTB", "XTB", AccountPurpose.Swing, false, "EUR", 100))).Content.ReadFromJsonAsync<TradingAccountDto>())!;

        (await client.PostAsync($"/api/accounts/{account.Id}/archive", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await client.GetFromJsonAsync<List<TradingAccountDto>>("/api/accounts"))!.Should().BeEmpty();
        (await client.GetFromJsonAsync<List<TradingAccountDto>>("/api/accounts?archived=true"))!.Should().ContainSingle(a => a.Archived);
        (await client.PostAsJsonAsync("/api/journal/trades", Open(account.Id))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task SystemTrade_InPaperPhase_RefusesARealAccountAndAcceptsADemoAccount()
    {
        await using TraderFactory factory = new();
        HttpClient client = await SignIn(factory, "owner@example.com");
        (await client.PutAsJsonAsync("/api/system-trading/plan", new SavePlanRequest(new TradingRules { RequireSetup = false, Checklist = [] }, string.Empty, "início", null))).EnsureSuccessStatusCode();
        TradingAccountDto real = (await (await client.PostAsJsonAsync("/api/accounts", new SaveTradingAccountRequest("XTB", "XTB", AccountPurpose.Swing, false, "EUR", 100))).Content.ReadFromJsonAsync<TradingAccountDto>())!;
        TradingAccountDto demo = (await (await client.PostAsJsonAsync("/api/accounts", new SaveTradingAccountRequest("XTB Demo", "XTB", AccountPurpose.Intraday, true, "EUR", 10_000))).Content.ReadFromJsonAsync<TradingAccountDto>())!;

        HttpResponseMessage refused = await client.PostAsJsonAsync("/api/system-trading/trades", new SystemTradeRequest(Open(real.Id), null, [], null, null, null));
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await refused.Content.ReadFromJsonAsync<SystemTradeResult>())!.Errors.Should().Contain(AccountRules.PaperPhaseError);

        HttpResponseMessage accepted = await client.PostAsJsonAsync("/api/system-trading/trades", new SystemTradeRequest(Open(demo.Id), null, [], null, null, null));
        accepted.StatusCode.Should().Be(HttpStatusCode.OK);
        (await accepted.Content.ReadFromJsonAsync<SystemTradeResult>())!.Trade!.AccountId.Should().Be(demo.Id);
    }
}
