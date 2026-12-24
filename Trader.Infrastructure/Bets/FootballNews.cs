using System.Collections.Concurrent;
using System.Xml;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Trader.Core.Abstractions;
using Trader.Core.Bets;

namespace Trader.Infrastructure.Bets;

public sealed class FootballNews(IHttpClientFactory httpClientFactory, TimeProvider timeProvider, ILogger<FootballNews> logger) : IFootballNews
{
    public const string ClientName = "football-news";

    private static readonly (string Name, string Url)[] Feeds =
    [
        ("Record", "https://www.record.pt/rss"),
        ("Maisfutebol", "https://maisfutebol.iol.pt/rss"),
        ("RTP", "https://www.rtp.pt/noticias/rss/futebol-nacional"),
        ("RTP", "https://www.rtp.pt/noticias/rss/desporto"),
        ("BBC", "https://feeds.bbci.co.uk/sport/football/rss.xml")
    ];

    private volatile IReadOnlyList<FootballHeadline> _headlines = [];

    public IReadOnlyList<FootballHeadline> Headlines => _headlines;

    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<FootballHeadline>[] read = await Task.WhenAll(Feeds.Select(f => ReadAsync(f.Name, f.Url, cancellationToken)));
        DateTimeOffset oldest = timeProvider.GetUtcNow() - HeadlineSelector.MaxAge;

        // The feeds only list the latest items, so earlier ones are kept until they expire.
        _headlines = read.SelectMany(r => r).Concat(_headlines)
            .Where(h => h.PublishedAt >= oldest)
            .DistinctBy(h => h.Url)
            .ToList();
    }

    private async Task<IReadOnlyList<FootballHeadline>> ReadAsync(string name, string url, CancellationToken cancellationToken)
    {
        try
        {
            using HttpClient client = httpClientFactory.CreateClient(ClientName);
            return FootballFeedParser.Parse(name, await client.GetStringAsync(url, cancellationToken));
        }
        catch (Exception ex) when (ex is HttpRequestException or XmlException || ex is TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Football feed {Url} failed: {Message}", url, ex.Message);
            return [];
        }
    }
}

public sealed class NewsForecaster(IServiceScopeFactory scopes, IFootballNews news, TimeProvider timeProvider) : INewsForecaster
{
    private readonly ConcurrentDictionary<long, string> _asked = [];

    public bool Enabled
    {
        get
        {
            using IServiceScope scope = scopes.CreateScope();
            return scope.ServiceProvider.GetRequiredService<IArenaLlm>().IsEnabled;
        }
    }

    public bool HasNewHeadlines(ForecastMatch match)
    {
        IReadOnlyList<FootballHeadline> headlines = Select(match);
        return headlines.Count > 0 && _asked.GetValueOrDefault(match.Id) != Signature(headlines);
    }

    public async Task<NewsForecast?> PredictAsync(ForecastMatch match, CancellationToken cancellationToken)
    {
        IReadOnlyList<FootballHeadline> headlines = Select(match);

        if (headlines.Count == 0 || FairOdds.FromOdds(match.HomeOdds, match.DrawOdds, match.AwayOdds) is not { } market)
        {
            return null;
        }

        _asked[match.Id] = Signature(headlines);
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        string? json = await scope.ServiceProvider.GetRequiredService<IArenaLlm>().CompleteJsonAsync(NewsPrompt.System, NewsPrompt.User(match, headlines), cancellationToken);
        return NewsAdjuster.Adjust(match, market, NewsPrompt.Read(json, match, headlines));
    }

    private IReadOnlyList<FootballHeadline> Select(ForecastMatch match) => HeadlineSelector.For(match.Home, match.Away, news.Headlines, timeProvider.GetUtcNow());

    private static string Signature(IEnumerable<FootballHeadline> headlines) => string.Join('|', headlines.Select(h => h.Url).Order());
}
