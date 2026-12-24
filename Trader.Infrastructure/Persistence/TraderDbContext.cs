using Trader.Core.Accounts;
using Trader.Core.Bets;
using Trader.Core.Arena;
using Trader.Core.Alerts;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Trader.Core.Journal;
using Trader.Core.Learning;
using Trader.Core.Models;
using Trader.Core.Projection;
using Trader.Core.Simulator;
using Trader.Core.TradingSystem;

namespace Trader.Infrastructure.Persistence;

public sealed class TraderDbContext(DbContextOptions<TraderDbContext> options) : IdentityDbContext<AppUser>(options)
{
    public DbSet<Instrument> Instruments => Set<Instrument>();
    public DbSet<ChartDrawing> ChartDrawings => Set<ChartDrawing>();
    public DbSet<Article> Articles => Set<Article>();
    public DbSet<Suggestion> Suggestions => Set<Suggestion>();
    public DbSet<AppSetting> AppSettings => Set<AppSetting>();
    public DbSet<MoveExplanationRecord> MoveExplanations => Set<MoveExplanationRecord>();
    public DbSet<PaperTrade> PaperTrades => Set<PaperTrade>();
    public DbSet<AlertRule> AlertRules => Set<AlertRule>();
    public DbSet<JournalTrade> JournalTrades => Set<JournalTrade>();
    public DbSet<TradingAccount> TradingAccounts => Set<TradingAccount>();
    public DbSet<Bet> Bets => Set<Bet>();
    public DbSet<BetTransfer> BetTransfers => Set<BetTransfer>();
    public DbSet<EuroMillionsDraw> EuroMillionsDraws => Set<EuroMillionsDraw>();
    public DbSet<EuroDreamsDraw> EuroDreamsDraws => Set<EuroDreamsDraw>();
    public DbSet<ForecastMatch> ForecastMatches => Set<ForecastMatch>();
    public DbSet<MatchForecast> MatchForecasts => Set<MatchForecast>();
    public DbSet<ValueSignal> ValueSignals => Set<ValueSignal>();
    public DbSet<StatMatch> StatMatches => Set<StatMatch>();
    public DbSet<StatForecast> StatForecasts => Set<StatForecast>();
    public DbSet<StatBet> StatBets => Set<StatBet>();
    public DbSet<Alert> Alerts => Set<Alert>();
    public DbSet<PriceAlert> PriceAlerts => Set<PriceAlert>();
    public DbSet<ProjectionRecord> ProjectionRecords => Set<ProjectionRecord>();
    public DbSet<LearningItem> LearningItems => Set<LearningItem>();
    public DbSet<TradingPlan> TradingPlans => Set<TradingPlan>();
    public DbSet<TradingSetup> TradingSetups => Set<TradingSetup>();
    public DbSet<TradeRecord> TradeRecords => Set<TradeRecord>();
    public DbSet<WeeklyReview> WeeklyReviews => Set<WeeklyReview>();
    public DbSet<ArenaTrade> ArenaTrades => Set<ArenaTrade>();
    public DbSet<ArenaEquity> ArenaEquity => Set<ArenaEquity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        ValueConverter<DateTimeOffset, long> utcTicks = new(
            value => value.UtcTicks,
            ticks => new DateTimeOffset(ticks, TimeSpan.Zero));

        modelBuilder.Entity<Article>(entity =>
        {
            entity.HasIndex(a => a.UrlHash).IsUnique();
            entity.HasIndex(a => a.TitleHash);
            entity.HasIndex(a => a.PublishedAt);
            entity.Property(a => a.PublishedAt).HasConversion(utcTicks);
            entity.Property(a => a.IngestedAt).HasConversion(utcTicks);
            entity.Property(a => a.Url).HasMaxLength(2048).IsRequired();
            entity.Property(a => a.UrlHash).HasMaxLength(64).IsRequired();
            entity.Property(a => a.TitleHash).HasMaxLength(64).IsRequired();
            entity.Property(a => a.Title).HasMaxLength(512).IsRequired();
            entity.Property(a => a.Source).HasMaxLength(128).IsRequired();
            entity.Property(a => a.SourceType).HasConversion<string>().HasMaxLength(16);
            entity.HasMany(a => a.Symbols).WithOne().HasForeignKey(s => s.ArticleId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ArticleSymbol>(entity =>
        {
            entity.HasKey(s => new { s.ArticleId, s.Symbol });
            entity.HasIndex(s => s.Symbol);
            entity.Property(s => s.Symbol).HasMaxLength(32).IsRequired();
        });

        modelBuilder.Entity<AlertRule>(entity =>
        {
            entity.HasIndex(r => r.UserId);
            entity.Property(r => r.UserId).HasMaxLength(450).IsRequired();
            entity.Property(r => r.Name).HasMaxLength(64).IsRequired();
            entity.Property(r => r.Symbol).HasMaxLength(32);
            entity.Property(r => r.AssetClass).HasConversion<string>().HasMaxLength(16);
            entity.Property(r => r.Direction).HasConversion<string>().HasMaxLength(8);
            entity.Property(r => r.EventKind).HasConversion<string>().HasMaxLength(32);
            entity.Property(r => r.Sentiment).HasConversion<string>().HasMaxLength(8);
            entity.Property(r => r.CreatedAt).HasConversion(utcTicks);
        });

        modelBuilder.Entity<PaperTrade>(entity =>
        {
            entity.HasIndex(t => new { t.UserId, t.Status });
            entity.Property(t => t.UserId).HasMaxLength(450).IsRequired();
            entity.Property(t => t.Symbol).HasMaxLength(32).IsRequired();
            entity.Property(t => t.Name).HasMaxLength(128).IsRequired();
            entity.Property(t => t.Direction).HasConversion<string>().HasMaxLength(8);
            entity.Property(t => t.Status).HasConversion<string>().HasMaxLength(16);
            entity.Property(t => t.OpenedAt).HasConversion(utcTicks);
            entity.Property(t => t.ClosedAt).HasConversion(utcTicks);
        });

        modelBuilder.Entity<MoveExplanationRecord>(entity =>
        {
            entity.HasIndex(r => new { r.Symbol, r.From, r.To });
            entity.Property(r => r.Symbol).HasMaxLength(32).IsRequired();
            entity.Property(r => r.NarrativeStatus).HasMaxLength(16).IsRequired();
            entity.Property(r => r.From).HasConversion(utcTicks);
            entity.Property(r => r.To).HasConversion(utcTicks);
            entity.Property(r => r.CreatedAt).HasConversion(utcTicks);
        });

        modelBuilder.Entity<Suggestion>(entity =>
        {
            entity.HasIndex(s => s.Status);
            entity.HasIndex(s => s.Symbol);
            entity.Property(s => s.Symbol).HasMaxLength(32).IsRequired();
            entity.Property(s => s.Name).HasMaxLength(128).IsRequired();
            entity.Property(s => s.Direction).HasConversion<string>().HasMaxLength(8);
            entity.Property(s => s.Status).HasConversion<string>().HasMaxLength(16);
            entity.Property(s => s.Horizon).HasConversion<string>().HasMaxLength(16).HasDefaultValue(SuggestionHorizon.Swing);
            entity.Property(s => s.ShadowReason).HasMaxLength(200);
            entity.Property(s => s.Variant).HasMaxLength(8).HasDefaultValue("A");
            entity.Property(s => s.CreatedAt).HasConversion(utcTicks);
            entity.Property(s => s.ExpiresAt).HasConversion(utcTicks);
            entity.Property(s => s.ClosedAt).HasConversion(utcTicks);
        });

        modelBuilder.Entity<JournalTrade>(entity =>
        {
            entity.HasIndex(t => new { t.UserId, t.Status });
            entity.Property(t => t.UserId).HasMaxLength(450).IsRequired();
            entity.Property(t => t.Symbol).HasMaxLength(32).IsRequired();
            entity.Property(t => t.Name).HasMaxLength(128).IsRequired();
            entity.Property(t => t.Platform).HasMaxLength(64);
            entity.Property(t => t.Notes).HasMaxLength(2000);
            entity.Property(t => t.Setup).HasMaxLength(40);
            entity.Property(t => t.Tags).HasMaxLength(120);
            entity.Property(t => t.Emotion).HasMaxLength(20);
            entity.Property(t => t.Direction).HasConversion<string>().HasMaxLength(8);
            entity.Property(t => t.Status).HasConversion<string>().HasMaxLength(16);
            entity.Property(t => t.EntryTime).HasConversion(utcTicks);
            entity.Property(t => t.ExitTime).HasConversion(utcTicks);
            entity.HasIndex(t => t.AccountId);
        });

        modelBuilder.Entity<Bet>(entity =>
        {
            entity.HasIndex(b => new { b.UserId, b.PlacedAt });
            entity.Property(b => b.UserId).HasMaxLength(450).IsRequired();
            entity.Property(b => b.Description).HasMaxLength(BetValidator.MaxDescription).IsRequired();
            entity.Property(b => b.Platform).HasMaxLength(64);
            entity.Property(b => b.Kind).HasConversion<string>().HasMaxLength(16);
            entity.Property(b => b.Status).HasConversion<string>().HasMaxLength(16);
            entity.Property(b => b.PlacedAt).HasConversion(utcTicks);
            entity.Property(b => b.SettledAt).HasConversion(utcTicks);
        });

        modelBuilder.Entity<BetTransfer>(entity =>
        {
            entity.HasIndex(t => new { t.UserId, t.Date });
            entity.Property(t => t.UserId).HasMaxLength(450).IsRequired();
            entity.Property(t => t.Platform).HasMaxLength(64).IsRequired();
            entity.Property(t => t.Note).HasMaxLength(200);
            entity.Property(t => t.Direction).HasConversion<string>().HasMaxLength(16);
            entity.Property(t => t.Date).HasConversion(utcTicks);
            entity.Property(t => t.CreatedAt).HasConversion(utcTicks);
        });

        modelBuilder.Entity<ForecastMatch>(entity =>
        {
            entity.HasIndex(m => m.EventId).IsUnique();
            entity.HasIndex(m => m.Start);
            entity.Property(m => m.EventId).HasMaxLength(450).IsRequired();
            entity.Property(m => m.Source).HasMaxLength(32);
            entity.Property(m => m.Competition).HasMaxLength(200);
            entity.Property(m => m.Home).HasMaxLength(200).IsRequired();
            entity.Property(m => m.Away).HasMaxLength(200).IsRequired();
            entity.Property(m => m.Start).HasConversion(utcTicks);
            entity.Property(m => m.OddsAt).HasConversion(utcTicks);
            entity.HasMany(m => m.Forecasts).WithOne().HasForeignKey(f => f.MatchId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MatchForecast>(entity =>
        {
            entity.HasIndex(f => new { f.MatchId, f.Forecaster, f.UserId }).IsUnique();
            entity.Property(f => f.Forecaster).HasConversion<string>().HasMaxLength(16);
            entity.Property(f => f.UserId).HasMaxLength(450);
            entity.Property(f => f.CreatedAt).HasConversion(utcTicks);
            entity.Property(f => f.Reason).HasMaxLength(300);
        });

        modelBuilder.Entity<ValueSignal>(entity =>
        {
            entity.HasIndex(s => new { s.MatchId, s.Outcome }).IsUnique();
            entity.Property(s => s.Source).HasMaxLength(32);
            entity.Property(s => s.Reference).HasMaxLength(32);
            entity.Property(s => s.FirstSeenAt).HasConversion(utcTicks);
            entity.Property(s => s.LastSeenAt).HasConversion(utcTicks);
            entity.HasOne(s => s.Match).WithMany().HasForeignKey(s => s.MatchId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<StatMatch>(entity =>
        {
            entity.HasIndex(m => new { m.LeagueId, m.Season });
            entity.HasIndex(m => m.Start);
            entity.Property(m => m.Id).ValueGeneratedNever();
            entity.Property(m => m.Home).HasMaxLength(200).IsRequired();
            entity.Property(m => m.Away).HasMaxLength(200).IsRequired();
            entity.Property(m => m.Referee).HasMaxLength(200);
            entity.Property(m => m.Status).HasConversion<string>().HasMaxLength(16);
            entity.Property(m => m.Start).HasConversion(utcTicks);
            entity.Property(m => m.StatsTriedAt).HasConversion(utcTicks);
        });

        modelBuilder.Entity<StatForecast>(entity =>
        {
            entity.HasIndex(f => new { f.MatchId, f.Kind }).IsUnique();
            entity.Property(f => f.Kind).HasConversion<string>().HasMaxLength(16);
            entity.Property(f => f.UpdatedAt).HasConversion(utcTicks);
            entity.HasOne(f => f.Match).WithMany().HasForeignKey(f => f.MatchId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<StatBet>(entity =>
        {
            entity.HasIndex(b => new { b.UserId, b.MatchId });
            entity.Property(b => b.UserId).HasMaxLength(450).IsRequired();
            entity.Property(b => b.Kind).HasConversion<string>().HasMaxLength(16);
            entity.Property(b => b.Side).HasConversion<string>().HasMaxLength(16);
            entity.Property(b => b.CreatedAt).HasConversion(utcTicks);
            entity.HasOne(b => b.Match).WithMany().HasForeignKey(b => b.MatchId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<EuroDreamsDraw>(entity =>
        {
            entity.HasIndex(d => d.Date).IsUnique();
        });

        modelBuilder.Entity<EuroMillionsDraw>(entity =>
        {
            entity.HasIndex(d => d.Date).IsUnique();
        });

        modelBuilder.Entity<TradingAccount>(entity =>
        {
            entity.HasIndex(a => a.UserId);
            entity.Property(a => a.UserId).HasMaxLength(450).IsRequired();
            entity.Property(a => a.Name).HasMaxLength(TradingAccountValidator.MaxNameLength).IsRequired();
            entity.Property(a => a.Platform).HasMaxLength(TradingAccountValidator.MaxPlatformLength).IsRequired();
            entity.Property(a => a.Purpose).HasConversion<string>().HasMaxLength(16);
            entity.Property(a => a.Currency).HasMaxLength(8).IsRequired();
            entity.Property(a => a.CreatedAt).HasConversion(utcTicks);
        });

        modelBuilder.Entity<TradingPlan>(entity =>
        {
            entity.HasIndex(p => new { p.UserId, p.Version }).IsUnique();
            entity.Property(p => p.UserId).HasMaxLength(450).IsRequired();
            entity.Property(p => p.Description).HasMaxLength(4000);
            entity.Property(p => p.ChangeNote).HasMaxLength(500);
            entity.Property(p => p.RulesJson).IsRequired();
            entity.Property(p => p.CreatedAt).HasConversion(utcTicks);
        });

        modelBuilder.Entity<TradingSetup>(entity =>
        {
            entity.HasIndex(s => s.UserId);
            entity.Property(s => s.UserId).HasMaxLength(450).IsRequired();
            entity.Property(s => s.Name).HasMaxLength(40).IsRequired();
            entity.Property(s => s.Description).HasMaxLength(2000);
            entity.Property(s => s.EntryCriteria).HasMaxLength(2000);
            entity.Property(s => s.ExitCriteria).HasMaxLength(2000);
            entity.Property(s => s.Checklist).HasMaxLength(4000);
            entity.Property(s => s.StrategyJson).IsRequired();
            entity.Property(s => s.CreatedAt).HasConversion(utcTicks);
        });

        modelBuilder.Entity<TradeRecord>(entity =>
        {
            entity.HasKey(r => r.TradeId);
            entity.Property(r => r.TradeId).ValueGeneratedNever();
            entity.HasIndex(r => r.UserId);
            entity.HasOne<JournalTrade>().WithOne().HasForeignKey<TradeRecord>(r => r.TradeId).OnDelete(DeleteBehavior.Cascade);
            entity.Property(r => r.UserId).HasMaxLength(450).IsRequired();
            entity.Property(r => r.SetupName).HasMaxLength(40);
            entity.Property(r => r.Phase).HasConversion<string>().HasMaxLength(16);
            entity.Property(r => r.Justification).HasMaxLength(1000);
            entity.Property(r => r.WentWell).HasMaxLength(1000);
            entity.Property(r => r.WentWrong).HasMaxLength(1000);
            entity.Property(r => r.Lesson).HasMaxLength(1000);
            entity.Property(r => r.ReviewedAt).HasConversion(utcTicks);
        });

        modelBuilder.Entity<WeeklyReview>(entity =>
        {
            entity.HasIndex(r => new { r.UserId, r.WeekStart });
            entity.Property(r => r.UserId).HasMaxLength(450).IsRequired();
            entity.Property(r => r.WhatWorked).HasMaxLength(2000);
            entity.Property(r => r.WhatFailed).HasMaxLength(2000);
            entity.Property(r => r.RuleBreaks).HasMaxLength(2000);
            entity.Property(r => r.Decision).HasMaxLength(2000);
            entity.Property(r => r.CreatedAt).HasConversion(utcTicks);
        });

        modelBuilder.Entity<PriceAlert>(entity =>
        {
            entity.HasIndex(a => new { a.UserId, a.TriggeredAt });
            entity.Property(a => a.UserId).HasMaxLength(450).IsRequired();
            entity.Property(a => a.Symbol).HasMaxLength(32).IsRequired();
            entity.Property(a => a.Note).HasMaxLength(200);
            entity.Property(a => a.Condition).HasConversion<string>().HasMaxLength(8);
            entity.Property(a => a.CreatedAt).HasConversion(utcTicks);
            entity.Property(a => a.TriggeredAt).HasConversion(utcTicks);
        });

        modelBuilder.Entity<ProjectionRecord>(entity =>
        {
            entity.HasIndex(r => r.CreatedAt);
            entity.HasIndex(r => new { r.Symbol, r.TargetTime, r.HorizonMinutes }).IsUnique();
            entity.Property(r => r.Symbol).HasMaxLength(32).IsRequired();
            entity.Property(r => r.Name).HasMaxLength(128).IsRequired();
            entity.Property(r => r.PlanDirection).HasConversion<string>().HasMaxLength(8);
            entity.Property(r => r.CreatedAt).HasConversion(utcTicks);
            entity.Property(r => r.OriginTime).HasConversion(utcTicks);
            entity.Property(r => r.TargetTime).HasConversion(utcTicks);
            entity.Property(r => r.ResolvedAt).HasConversion(utcTicks);
        });

        modelBuilder.Entity<LearningItem>(entity =>
        {
            entity.HasIndex(i => i.CreatedAt);
            entity.Property(i => i.Title).HasMaxLength(LearningRules.MaxTitleLength).IsRequired();
            entity.Property(i => i.Kind).HasConversion<string>().HasMaxLength(8);
            entity.Property(i => i.Category).HasMaxLength(LearningRules.MaxCategoryLength);
            entity.Property(i => i.Url).HasMaxLength(LearningRules.MaxUrlLength);
            entity.Property(i => i.FileName).HasMaxLength(260);
            entity.Property(i => i.StoredName).HasMaxLength(64);
            entity.Property(i => i.CreatedAt).HasConversion(utcTicks);
        });

        modelBuilder.Entity<Alert>(entity =>
        {
            entity.Property(a => a.UserId).HasMaxLength(450);
            entity.HasIndex(a => a.CreatedAt);
            entity.Property(a => a.Symbol).HasMaxLength(32).IsRequired();
            entity.Property(a => a.Title).HasMaxLength(128).IsRequired();
            entity.Property(a => a.Message).HasMaxLength(256).IsRequired();
            entity.Property(a => a.Kind).HasConversion<string>().HasMaxLength(16);
            entity.Property(a => a.CreatedAt).HasConversion(utcTicks);
        });

        modelBuilder.Entity<AppSetting>(entity =>
        {
            entity.HasKey(s => s.Key);
            entity.Property(s => s.Key).HasMaxLength(64);
            entity.Property(s => s.Value).IsRequired();
        });

        modelBuilder.Entity<ChartDrawing>(entity =>
        {
            entity.HasIndex(d => d.Symbol).IsUnique();
            entity.Property(d => d.Symbol).HasMaxLength(32).IsRequired();
            entity.Property(d => d.Json).IsRequired();
        });

        modelBuilder.Entity<ArenaTrade>(entity =>
        {
            entity.HasIndex(t => new { t.BotKey, t.Status });
            entity.Property(t => t.BotKey).HasMaxLength(32).IsRequired();
            entity.Property(t => t.Symbol).HasMaxLength(32).IsRequired();
            entity.Property(t => t.Name).HasMaxLength(128).IsRequired();
            entity.Property(t => t.AssetClass).HasConversion<string>().HasMaxLength(16);
            entity.Property(t => t.Direction).HasConversion<string>().HasMaxLength(8);
            entity.Property(t => t.Status).HasConversion<string>().HasMaxLength(16);
            entity.Property(t => t.ExitReason).HasMaxLength(16);
            entity.Property(t => t.Reason).HasMaxLength(1000).IsRequired();
            entity.Property(t => t.SignalBarTime).HasConversion(utcTicks);
            entity.Property(t => t.DecidedAt).HasConversion(utcTicks);
            entity.Property(t => t.OpenedAt).HasConversion(utcTicks);
            entity.Property(t => t.ClosedAt).HasConversion(utcTicks);
        });

        modelBuilder.Entity<ArenaEquity>(entity =>
        {
            entity.HasIndex(e => new { e.BotKey, e.Day }).IsUnique();
            entity.Property(e => e.BotKey).HasMaxLength(32).IsRequired();
        });

        modelBuilder.Entity<Instrument>(entity =>
        {
            entity.HasIndex(i => i.Symbol).IsUnique();
            entity.Property(i => i.Symbol).HasMaxLength(32).IsRequired();
            entity.Property(i => i.Name).HasMaxLength(128).IsRequired();
            entity.Property(i => i.Currency).HasMaxLength(8).IsRequired();
            entity.Property(i => i.AssetClass).HasConversion<string>().HasMaxLength(16);
            entity.HasData(InstrumentSeed.All);
        });
    }
}
