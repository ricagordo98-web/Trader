using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Trader.Core.Abstractions;
using Trader.Core.Bets;
using Trader.Infrastructure.Persistence;

namespace Trader.Infrastructure.Bets;

public sealed class MatchStatsOptions
{
    public const string SectionName = "Sources:MatchStats";

    public string ApiKey { get; set; } = string.Empty;

    public int HistorySeasons { get; set; } = 5;

    public int StatsPerCycle { get; set; } = 1000;

    public TimeSpan RequestSpacing { get; set; } = TimeSpan.FromMilliseconds(200);
}

public sealed partial class MatchStatsFeed(IHttpClientFactory httpClientFactory, IServiceScopeFactory scopes, IOptions<MatchStatsOptions> options, TimeProvider timeProvider, ILogger<MatchStatsFeed> logger) : IMatchStatsFeed, IDisposable
{
    public const string ClientName = "match-stats";

    private const int SeasonStartMonth = 7;
    private const int PageSize = 200;
    private const int SaveEvery = 50;
    private const int MaxTries = 3;
    private const int QuotaReserve = 500;
    private static readonly (int Id, string Name)[] Covered =
        [(2, "Liga Portugal"), (1, "Premier League"), (3, "La Liga"), (4, "Serie A"), (5, "Bundesliga"), (6, "Ligue 1")];
    private static readonly TimeSpan CurrentSeasonAge = TimeSpan.FromHours(3);
    private static readonly TimeSpan StatsDelay = TimeSpan.FromHours(3);
    private static readonly TimeSpan RetryAfter = TimeSpan.FromHours(12);
    private static readonly TimeSpan RefereeWindow = TimeSpan.FromDays(7);

    private readonly SemaphoreSlim _refreshing = new(1, 1);
    private readonly SemaphoreSlim _building = new(1, 1);
    private readonly Dictionary<int, DateTimeOffset> _currentAt = [];
    private volatile IReadOnlyDictionary<int, StatLeague>? _models;
    private volatile string? _note;
    private DateTimeOffset _pausedUntil = DateTimeOffset.MinValue;
    private int? _quotaLeft;

    public bool Configured => !string.IsNullOrWhiteSpace(options.Value.ApiKey);

    public string? Note => _note;

    public IReadOnlyList<(int Id, string Name)> Leagues => Covered;

    public async Task<IReadOnlyDictionary<int, StatLeague>> ModelsAsync(CancellationToken cancellationToken)
    {
        if (_models is { } ready)
        {
            return ready;
        }

        await _building.WaitAsync(cancellationToken);

        try
        {
            return _models ??= await BuildAsync(cancellationToken);
        }
        finally
        {
            _building.Release();
        }
    }

    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        if (!Configured || timeProvider.GetUtcNow() < _pausedUntil || !await _refreshing.WaitAsync(0, cancellationToken))
        {
            return;
        }

        try
        {
            _note = null;
            int left = options.Value.StatsPerCycle;

            foreach ((int league, _) in Covered)
            {
                await using AsyncServiceScope scope = scopes.CreateAsyncScope();
                TraderDbContext dbContext = scope.ServiceProvider.GetRequiredService<TraderDbContext>();
                await SyncMatchesAsync(dbContext, league, cancellationToken);
                int read = await SyncStatsAsync(dbContext, league, left, cancellationToken);
                left -= read;

                // The first league is usable while the others are still loading.
                if (read > 0)
                {
                    _models = await BuildAsync(cancellationToken);
                }
            }
        }
        catch (FeedException ex)
        {
            _note = ex.Message;
            _models = await BuildAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Match statistics failed: {Message}", ex.Message);
            _note = "Não consegui ler as estatísticas da BSD. Tento de novo no próximo ciclo.";
        }
        finally
        {
            _refreshing.Release();
        }
    }

    public void Dispose()
    {
        _refreshing.Dispose();
        _building.Dispose();
    }

    private async Task<IReadOnlyDictionary<int, StatLeague>> BuildAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        TraderDbContext dbContext = scope.ServiceProvider.GetRequiredService<TraderDbContext>();
        List<StatMatch> played = await dbContext.StatMatches.AsNoTracking().Where(m => m.HasStats).ToListAsync(cancellationToken);
        return await Task.Run(() => Covered.ToDictionary(l => l.Id, l => new StatLeague(l.Id, played.Where(m => m.LeagueId == l.Id).ToList())), cancellationToken);
    }

    private async Task SyncMatchesAsync(TraderDbContext dbContext, int league, CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        int current = now.Month >= SeasonStartMonth ? now.Year : now.Year - 1;
        List<int> known = await dbContext.StatMatches.Where(m => m.LeagueId == league).Select(m => m.Season).Distinct().ToListAsync(cancellationToken);
        bool currentDue = now - _currentAt.GetValueOrDefault(league) >= CurrentSeasonAge;
        List<int> due = Enumerable.Range(0, options.Value.HistorySeasons + 1)
            .Select(i => current - i)
            .Where(year => year == current ? currentDue : !known.Contains(year))
            .ToList();

        if (due.Count > 0)
        {
            using JsonDocument document = await GetAsync($"leagues/{league}/seasons/", cancellationToken);
            Dictionary<int, int> seasons = MatchStatsParser.Seasons(document.RootElement).GroupBy(s => s.Year).ToDictionary(g => g.Key, g => g.First().Id);

            foreach (int year in due.Where(seasons.ContainsKey))
            {
                await StoreSeasonAsync(dbContext, league, year, seasons[year], cancellationToken);
            }

            _currentAt[league] = now;
        }

        await NameRefereesAsync(dbContext, league, now, cancellationToken);
    }

    private async Task StoreSeasonAsync(TraderDbContext dbContext, int league, int year, int seasonId, CancellationToken cancellationToken)
    {
        List<StatMatch> read = [];
        bool more = true;

        for (int offset = 0; more; offset += PageSize)
        {
            using JsonDocument page = await GetAsync($"events/?season_id={seasonId}&limit={PageSize}&offset={offset}", cancellationToken);
            read.AddRange(MatchStatsParser.Matches(page.RootElement, league, year));
            more = page.RootElement.GetProperty("next").ValueKind == JsonValueKind.String;
        }

        Dictionary<long, StatMatch> known = await dbContext.StatMatches.Where(m => m.LeagueId == league && m.Season == year).ToDictionaryAsync(m => m.Id, cancellationToken);

        foreach (StatMatch match in read.DistinctBy(m => m.Id))
        {
            if (!known.TryGetValue(match.Id, out StatMatch? stored))
            {
                dbContext.StatMatches.Add(match);
                continue;
            }

            if (stored.RefereeId != match.RefereeId)
            {
                stored.RefereeId = match.RefereeId;
                stored.Referee = null;
            }

            stored.Start = match.Start;
            stored.Status = match.Status;
            stored.RegularStage = match.RegularStage;
            stored.HomeGoals = match.HomeGoals;
            stored.AwayGoals = match.AwayGoals;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task NameRefereesAsync(TraderDbContext dbContext, int league, DateTimeOffset now, CancellationToken cancellationToken)
    {
        DateTimeOffset limit = now + RefereeWindow;
        List<StatMatch> unnamed = await dbContext.StatMatches
            .Where(m => m.LeagueId == league && m.Start > now && m.Start <= limit && m.RefereeId != null && m.Referee == null)
            .ToListAsync(cancellationToken);

        foreach (IGrouping<int, StatMatch> group in unnamed.GroupBy(m => m.RefereeId!.Value))
        {
            using JsonDocument document = await GetAsync($"referees/{group.Key}/", cancellationToken);

            foreach (StatMatch match in group)
            {
                match.Referee = document.RootElement.GetProperty("name").GetString();
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task<int> SyncStatsAsync(TraderDbContext dbContext, int league, int limit, CancellationToken cancellationToken)
    {
        DateTimeOffset now = timeProvider.GetUtcNow();
        DateTimeOffset ended = now - StatsDelay;
        DateTimeOffset retry = now - RetryAfter;
        List<StatMatch> pending = await dbContext.StatMatches
            .Where(m => m.LeagueId == league && m.Status == StatMatchStatus.Finished && !m.HasStats && m.Start <= ended && m.StatsTries < MaxTries && (m.StatsTriedAt == null || m.StatsTriedAt <= retry))
            .OrderByDescending(m => m.Start)
            .Take(limit)
            .ToListAsync(cancellationToken);
        int read = 0;

        try
        {
            foreach (StatMatch match in pending)
            {
                if (_quotaLeft < QuotaReserve)
                {
                    _note = "Já usei quase todos os pedidos grátis de hoje à BSD. O resto do histórico continua amanhã.";
                    break;
                }

                using JsonDocument document = await GetAsync($"events/{match.Id}/stats/", cancellationToken);
                match.StatsTries++;
                match.StatsTriedAt = now;
                MatchStatsParser.ApplyStats(match, document.RootElement);
                read++;

                if (read % SaveEvery == 0)
                {
                    await dbContext.SaveChangesAsync(cancellationToken);
                }
            }
        }
        finally
        {
            await dbContext.SaveChangesAsync(CancellationToken.None);
        }

        return read;
    }

    private async Task<JsonDocument> GetAsync(string path, CancellationToken cancellationToken)
    {
        await Task.Delay(options.Value.RequestSpacing, cancellationToken);
        using HttpClient client = httpClientFactory.CreateClient(ClientName);
        using HttpRequestMessage request = new(HttpMethod.Get, path);
        request.Headers.TryAddWithoutValidation("Authorization", $"Token {options.Value.ApiKey.Trim()}");
        using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);

        if (response.Headers.TryGetValues("ratelimit", out IEnumerable<string>? values) && RemainingPattern().Match(string.Join(' ', values)) is { Success: true } remaining)
        {
            _quotaLeft = int.Parse(remaining.Groups[1].Value, CultureInfo.InvariantCulture);
        }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            _pausedUntil = timeProvider.GetUtcNow() + (response.Headers.RetryAfter?.Delta ?? TimeSpan.FromHours(1));
            throw new FeedException("A BSD pediu para abrandar. Continuo quando ela deixar.");
        }

        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new FeedException("A BSD recusou a chave. Confirma-a na configuração do servidor.");
        }

        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
    }

    [GeneratedRegex(@"r=(\d+)")]
    private static partial Regex RemainingPattern();

    private sealed class FeedException(string message) : Exception(message);
}

public sealed class MatchStatsWorker(IServiceScopeFactory scopes, IMatchStatsFeed feed, ILogger<MatchStatsWorker> logger) : BackgroundService
{
    private static readonly TimeSpan StartDelay = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!feed.Configured)
        {
            return;
        }

        try
        {
            await Task.Delay(StartDelay, stoppingToken);
            using PeriodicTimer timer = new(CheckEvery);

            do
            {
                try
                {
                    await feed.RefreshAsync(stoppingToken);
                    await using AsyncServiceScope scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<IMatchStatsService>().StoreForecastsAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Match statistics cycle failed");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
        }
    }
}
