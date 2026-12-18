namespace Trader.Core.Bets;

public enum BetKind
{
    Sports,
    EuroMillions,
    Other,
    EuroDreams,
    Totoloto
}

public enum BetStatus
{
    Pending,
    Won,
    Lost,
    Void
}

public sealed class Bet
{
    public long Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public DateTimeOffset PlacedAt { get; set; }
    public BetKind Kind { get; set; }
    public string Description { get; set; } = string.Empty;
    public string Platform { get; set; } = string.Empty;
    public double Stake { get; set; }
    public double? Odds { get; set; }
    public double? ClosingOdds { get; set; }
    public BetStatus Status { get; set; }
    public double Returned { get; set; }
    public DateTimeOffset? SettledAt { get; set; }
}

public sealed record SaveBetRequest(DateTimeOffset? PlacedAt, BetKind Kind, string Description, string? Platform, double Stake, double? Odds);

public sealed record SettleBetRequest(BetStatus Status, double? Returned);

public sealed record ClosingOddsRequest(double ClosingOdds);

public sealed record BetLimits(double MonthlyLossLimit, double MonthlyStakeLimit);

public sealed record BetLimitsState(
    double MonthlyLossLimit = 0,
    double MonthlyStakeLimit = 0,
    double? PendingLossLimit = null,
    double? PendingStakeLimit = null,
    DateTimeOffset? PendingEffectiveAt = null,
    DateTimeOffset? PausedUntil = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public BetLimits Effective => new(MonthlyLossLimit, MonthlyStakeLimit);
}

public enum TransferDirection
{
    Deposit,
    Withdrawal
}

public sealed class BetTransfer
{
    public long Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public DateTimeOffset Date { get; set; }
    public string Platform { get; set; } = string.Empty;
    public TransferDirection Direction { get; set; }
    public double Amount { get; set; }
    public string Note { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed record SaveTransferRequest(DateTimeOffset? Date, string Platform, TransferDirection Direction, double Amount, string? Note);

public sealed record TransferDto(long Id, DateTimeOffset Date, string Platform, TransferDirection Direction, double Amount, string Note, bool CanDelete);

public sealed record PlatformCash(string Platform, double Deposited, double Withdrawn, double NetCash);

public sealed record CashSummary(double Deposited, double Withdrawn, double NetCash, IReadOnlyList<PlatformCash> ByPlatform, double EstimatedBalance);

public sealed record PauseRequest(DateTimeOffset Until);

public sealed record LimitsSaveResult(IReadOnlyList<string> Errors, bool Delayed, DateTimeOffset? EffectiveAt);

public sealed record BetTrackRecord(
    int Settled,
    double? Roi,
    double? RoiLow,
    double? RoiHigh,
    double? AverageOdds,
    int? BetsNeeded,
    int ClvCount,
    double? AverageClv,
    double? ClvPositiveShare,
    string Reading);

public sealed record BetDto(
    long Id,
    DateTimeOffset PlacedAt,
    BetKind Kind,
    string Description,
    string Platform,
    double Stake,
    double? Odds,
    BetStatus Status,
    double Returned,
    double? Net,
    DateTimeOffset? SettledAt,
    double? ClosingOdds = null);

public sealed record KindSummary(BetKind Kind, int Count, double Staked, double Net);

public sealed record BetSummary(
    double SettledStaked,
    double Returned,
    double Net,
    double? Roi,
    int Count,
    int Pending,
    double MonthStaked,
    double MonthNet,
    int LosingStreak,
    IReadOnlyList<KindSummary> ByKind,
    double MonthPendingStaked = 0);

public enum BetDeleteResult
{
    Deleted,
    NotFound,
    NotAllowed
}

public sealed record BetsOverview(
    IReadOnlyList<BetDto> Bets,
    BetSummary Summary,
    BetLimitsState Limits,
    IReadOnlyList<string> Warnings,
    string? BlockedReason,
    IReadOnlyList<TransferDto> Transfers,
    CashSummary Cash,
    BetTrackRecord Track,
    BetBreakdown? Breakdown = null);

public static class BetCalculator
{
    public static double? Net(Bet bet) => bet.Status switch
    {
        BetStatus.Won => bet.Returned - bet.Stake,
        BetStatus.Lost => -bet.Stake,
        BetStatus.Void => 0,
        _ => null
    };

    public static BetDto ToDto(Bet bet) => new(bet.Id, bet.PlacedAt, bet.Kind, bet.Description, bet.Platform, bet.Stake, bet.Odds, bet.Status, bet.Returned, Net(bet), bet.SettledAt, bet.ClosingOdds);

    public static BetSummary Summarize(IReadOnlyList<Bet> bets, DateTimeOffset now, TimeZoneInfo zone)
    {
        List<Bet> settled = bets.Where(b => b.Status is BetStatus.Won or BetStatus.Lost).ToList();
        double staked = settled.Sum(b => b.Stake);
        double net = bets.Sum(b => Net(b) ?? 0);
        double returned = settled.Sum(b => b.Status == BetStatus.Won ? b.Returned : 0);

        return new BetSummary(
            staked,
            returned,
            net,
            staked > 0 ? settled.Sum(b => Net(b)!.Value) / staked : null,
            bets.Count,
            bets.Count(b => b.Status == BetStatus.Pending),
            MonthStaked(bets, now, zone),
            MonthNet(bets, now, zone),
            LosingStreak(bets),
            bets.GroupBy(b => b.Kind).Select(g => new KindSummary(g.Key, g.Count(), g.Where(b => b.Status != BetStatus.Void).Sum(b => b.Stake), g.Sum(b => Net(b) ?? 0))).ToList(),
            MonthPendingStaked(bets, now, zone));
    }

    public static double MonthStaked(IEnumerable<Bet> bets, DateTimeOffset now, TimeZoneInfo zone) =>
        bets.Where(b => b.Status != BetStatus.Void && SameMonth(b.PlacedAt, now, zone)).Sum(b => b.Stake);

    public static double MonthPendingStaked(IEnumerable<Bet> bets, DateTimeOffset now, TimeZoneInfo zone) =>
        bets.Where(b => b.Status == BetStatus.Pending && SameMonth(b.PlacedAt, now, zone)).Sum(b => b.Stake);

    public static double MonthNet(IEnumerable<Bet> bets, DateTimeOffset now, TimeZoneInfo zone) =>
        bets.Where(b => SameMonth(b.PlacedAt, now, zone)).Sum(b => Net(b) ?? 0);

    public static int LosingStreak(IEnumerable<Bet> bets)
    {
        int streak = 0;

        foreach (Bet bet in bets.Where(b => b.Status is BetStatus.Won or BetStatus.Lost).OrderByDescending(b => b.PlacedAt))
        {
            if (bet.Status != BetStatus.Lost)
            {
                break;
            }

            streak++;
        }

        return streak;
    }

    private static bool SameMonth(DateTimeOffset when, DateTimeOffset now, TimeZoneInfo zone)
    {
        DateTime a = TimeZoneInfo.ConvertTime(when, zone).DateTime;
        DateTime b = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        return a.Year == b.Year && a.Month == b.Month;
    }
}

public static class BetGuard
{
    public const int StreakWarning = 3;

    public static readonly TimeSpan ChasingWindow = TimeSpan.FromMinutes(60);
    public const double EscalationFactor = 2;
    public const int EscalationMinHistory = 5;

    public static string? CanPlace(IReadOnlyList<Bet> bets, BetLimits limits, double stake, DateTimeOffset now, TimeZoneInfo zone, DateTimeOffset? pausedUntil = null)
    {
        if (pausedUntil is { } until && until > now)
        {
            return $"Estás em pausa até {TimeZoneInfo.ConvertTime(until, zone):dd/MM/yyyy HH:mm}. A pausa que escolheste não se pode encurtar.";
        }

        if (limits.MonthlyStakeLimit > 0 && BetCalculator.MonthStaked(bets, now, zone) + stake > limits.MonthlyStakeLimit + 1e-9)
        {
            return $"Com esta aposta passavas o teu limite de {limits.MonthlyStakeLimit:0.##} apostados este mês.";
        }

        if (limits.MonthlyLossLimit > 0 && WorstCase(bets, stake, now, zone) < -limits.MonthlyLossLimit - 1e-9)
        {
            return $"No pior caso (perderes também as apostas por resolver e esta) passavas o teu limite de perdas deste mês ({limits.MonthlyLossLimit:0.##}). Não apostes mais este mês.";
        }

        return null;
    }

    public static double WorstCase(IReadOnlyList<Bet> bets, double stake, DateTimeOffset now, TimeZoneInfo zone) =>
        BetCalculator.MonthNet(bets, now, zone) - BetCalculator.MonthPendingStaked(bets, now, zone) - stake;

    public static IReadOnlyList<string> ChasingWarnings(IReadOnlyList<Bet> bets, DateTimeOffset now)
    {
        List<string> warnings = [];
        Bet? lastLoss = bets.Where(b => b.Status == BetStatus.Lost && b.SettledAt is not null).OrderByDescending(b => b.SettledAt).FirstOrDefault();

        if (lastLoss?.SettledAt is { } settled && now - settled <= ChasingWindow && now >= settled)
        {
            warnings.Add($"Perdeste uma aposta há {(int)(now - settled).TotalMinutes} min. Apostar logo a seguir para recuperar é o erro mais comum: espera, respira e só volta se for uma aposta que já tinhas planeado.");
        }

        if (lastLoss?.SettledAt is { } lossAt)
        {
            List<Bet> after = bets.Where(b => b.PlacedAt > lossAt).ToList();
            List<Bet> before = bets.Where(b => b.PlacedAt <= lossAt && b.Status != BetStatus.Void).ToList();

            if (before.Count >= EscalationMinHistory && after.Count > 0 && after.Max(b => b.Stake) > EscalationFactor * before.Average(b => b.Stake))
            {
                warnings.Add($"Depois da última perda apostaste mais do dobro do teu valor habitual ({before.Average(b => b.Stake):0.##}). Subir o valor para recuperar é como se perdem bancadas.");
            }
        }

        return warnings;
    }

    public static IReadOnlyList<string> Warnings(IReadOnlyList<Bet> bets, BetLimits limits, DateTimeOffset now, TimeZoneInfo zone)
    {
        List<string> warnings = [.. ChasingWarnings(bets, now)];

        if (limits.MonthlyLossLimit <= 0 && limits.MonthlyStakeLimit <= 0)
        {
            warnings.Add("Ainda não definiste limites mensais. Define-os antes de apostar: são o que te protege.");
        }

        if (BetCalculator.LosingStreak(bets) >= StreakWarning)
        {
            warnings.Add($"Tens {BetCalculator.LosingStreak(bets)} perdas seguidas. Não aumentes o valor nem apostes para recuperar: faz uma pausa.");
        }

        if (limits.MonthlyStakeLimit > 0 && BetCalculator.MonthStaked(bets, now, zone) >= 0.8 * limits.MonthlyStakeLimit)
        {
            warnings.Add("Já gastaste 80% ou mais do teu limite mensal de apostas.");
        }

        if (limits.MonthlyLossLimit > 0 && BetCalculator.MonthNet(bets, now, zone) <= -0.8 * limits.MonthlyLossLimit)
        {
            warnings.Add("Já perdeste 80% ou mais do teu limite mensal de perdas.");
        }

        return warnings;
    }
}

public static class BetValidator
{
    public const int MaxDescription = 200;

    public static IReadOnlyList<string> ValidateNew(SaveBetRequest request)
    {
        List<string> errors = [];

        if (!double.IsFinite(request.Stake) || request.Stake <= 0 || request.Stake > 1_000_000)
        {
            errors.Add("O valor apostado tem de ser positivo.");
        }

        if (request.Odds is { } odds && (!double.IsFinite(odds) || odds <= 1 || odds > 10_000))
        {
            errors.Add("As odds decimais têm de ser maiores que 1.");
        }

        if (string.IsNullOrWhiteSpace(request.Description) || request.Description.Trim().Length > MaxDescription)
        {
            errors.Add($"Descreve a aposta (até {MaxDescription} caracteres).");
        }

        if (!Enum.IsDefined(request.Kind))
        {
            errors.Add("Tipo de aposta inválido.");
        }

        return errors;
    }

    public static IReadOnlyList<string> ValidateLimits(BetLimits limits)
    {
        bool IsBad(double v) => !double.IsFinite(v) || v < 0 || v > 1_000_000;
        return IsBad(limits.MonthlyLossLimit) || IsBad(limits.MonthlyStakeLimit) ? ["Os limites têm de ser zero (desligado) ou positivos."] : [];
    }

    public static string? ValidateClosingOdds(double closingOdds) =>
        double.IsFinite(closingOdds) && closingOdds > 1 && closingOdds <= 10_000 ? null : "As odds de fecho têm de ser maiores que 1.";

    public static IReadOnlyList<string> ValidateTransfer(SaveTransferRequest request)
    {
        List<string> errors = [];

        if (!double.IsFinite(request.Amount) || request.Amount <= 0 || request.Amount > 10_000_000)
        {
            errors.Add("O valor tem de ser positivo.");
        }

        if (string.IsNullOrWhiteSpace(request.Platform) || request.Platform.Trim().Length > 64)
        {
            errors.Add("Indica o operador (até 64 caracteres).");
        }

        if (!Enum.IsDefined(request.Direction))
        {
            errors.Add("Escolhe depósito ou levantamento.");
        }

        if ((request.Note?.Length ?? 0) > 200)
        {
            errors.Add("Nota demasiado longa.");
        }

        return errors;
    }

    public static string? Settle(Bet bet, SettleBetRequest request, out double returned)
    {
        returned = 0;

        switch (request.Status)
        {
            case BetStatus.Won:
                returned = request.Returned ?? (bet.Odds is { } odds ? bet.Stake * odds : 0);

                if (!double.IsFinite(returned) || returned <= 0)
                {
                    return "Indica quanto recebeste (ou as odds da aposta).";
                }

                return null;
            case BetStatus.Lost:
                return null;
            case BetStatus.Void:
                returned = bet.Stake;
                return null;
            default:
                return "Escolhe ganha, perdida ou anulada.";
        }
    }
}
