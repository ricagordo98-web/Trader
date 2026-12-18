using Trader.Core.Journal;
using Trader.Core.TradingSystem;

namespace Trader.Core.Accounts;

public enum AccountPurpose
{
    LongTerm,
    Swing,
    Intraday
}

public sealed class TradingAccount
{
    public long Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Platform { get; set; } = string.Empty;
    public AccountPurpose Purpose { get; set; }
    public bool IsDemo { get; set; }
    public string Currency { get; set; } = "EUR";
    public double StartingCapital { get; set; }
    public bool Archived { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed record SaveTradingAccountRequest(
    string Name,
    string Platform,
    AccountPurpose Purpose,
    bool IsDemo,
    string Currency,
    double StartingCapital);

public sealed record AccountSummary(
    double Balance,
    double RealizedPnl,
    double TodayPnl,
    int OpenTrades,
    int ClosedTrades,
    double? AverageR);

public sealed record TradingAccountDto(
    long Id,
    string Name,
    string Platform,
    AccountPurpose Purpose,
    bool IsDemo,
    string Currency,
    double StartingCapital,
    bool Archived,
    AccountSummary Summary);

public static class AccountPurposes
{
    public static string Label(AccountPurpose purpose) => purpose switch
    {
        AccountPurpose.LongTerm => "Longo prazo",
        AccountPurpose.Swing => "Swing",
        AccountPurpose.Intraday => "Intraday",
        _ => purpose.ToString()
    };
}

public static class AccountCalculator
{
    public static AccountSummary Summarize(TradingAccount account, IEnumerable<JournalTradeDto> trades, DateTimeOffset now, TimeZoneInfo zone)
    {
        List<JournalTradeDto> own = trades.Where(t => t.AccountId == account.Id).ToList();
        List<JournalTradeDto> closed = own.Where(t => t.Status == TradeStatus.Closed && t.NetPnl is not null).ToList();
        DateTime today = TimeZoneInfo.ConvertTime(now, zone).Date;

        double realized = closed.Sum(t => t.NetPnl!.Value);
        double todayPnl = closed
            .Where(t => t.ExitTime is { } exit && TimeZoneInfo.ConvertTime(exit, zone).Date == today)
            .Sum(t => t.NetPnl!.Value);
        List<double> rs = closed.Where(t => t.RMultiple is not null).Select(t => t.RMultiple!.Value).ToList();

        return new AccountSummary(
            account.StartingCapital + realized,
            realized,
            todayPnl,
            own.Count(t => t.Status == TradeStatus.Open),
            closed.Count,
            rs.Count > 0 ? rs.Average() : null);
    }
}

public static class AccountRules
{
    public const string PaperPhaseError = "Na fase de papel do teu sistema só podes usar contas demo.";

    public static bool IsAllowed(TradingAccount account, SystemPhase phase) =>
        !account.Archived && (phase != SystemPhase.Paper || account.IsDemo);

    public static IReadOnlyList<SaveTradingAccountRequest> Suggested { get; } =
    [
        new("Trading 212", "Trading 212", AccountPurpose.LongTerm, false, "EUR", 400),
        new("XTB", "XTB", AccountPurpose.Swing, false, "EUR", 100),
        new("XTB Demo", "XTB", AccountPurpose.Intraday, true, "EUR", 10_000)
    ];
}

public static class TradingAccountValidator
{
    public const int MaxNameLength = 40;
    public const int MaxPlatformLength = 40;

    public static IReadOnlyList<string> Validate(SaveTradingAccountRequest request)
    {
        List<string> errors = [];

        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > MaxNameLength)
        {
            errors.Add($"Dá um nome à conta (até {MaxNameLength} caracteres).");
        }

        if (string.IsNullOrWhiteSpace(request.Platform) || request.Platform.Trim().Length > MaxPlatformLength)
        {
            errors.Add($"Indica a plataforma (até {MaxPlatformLength} caracteres).");
        }

        if (!Enum.IsDefined(request.Purpose))
        {
            errors.Add("Escolhe o tipo de trading da conta.");
        }

        if (string.IsNullOrWhiteSpace(request.Currency) || request.Currency.Trim().Length is < 3 or > 8)
        {
            errors.Add("Indica a moeda da conta (ex.: EUR).");
        }

        if (!double.IsFinite(request.StartingCapital) || request.StartingCapital is < 0 or > 1_000_000_000)
        {
            errors.Add("O capital inicial tem de ser zero ou positivo.");
        }

        return errors;
    }
}
