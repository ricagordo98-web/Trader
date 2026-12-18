using System.Text;
using Microsoft.Extensions.Logging;
using Trader.Core.Abstractions;
using Trader.Core.Bets;

namespace Trader.Infrastructure.Bets;

public sealed class BetclicPageClient(HttpClient httpClient) : IBetclicPage
{
    public async Task<string> GetHomeAsync(CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await httpClient.GetAsync(string.Empty, cancellationToken);
        response.EnsureSuccessStatusCode();
        byte[] bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);

        try
        {
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }
}

public sealed class OddsService(IBetclicPage page, TimeProvider timeProvider, ILogger<OddsService> logger) : IOddsService
{
    public static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan MinRefresh = TimeSpan.FromMinutes(2);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static OddsSnapshot? _cached;
    private static DateTimeOffset _lastAttempt = DateTimeOffset.MinValue;

    public static void ResetCache()
    {
        _cached = null;
        _lastAttempt = DateTimeOffset.MinValue;
    }

    public async Task<OddsSnapshot> GetAsync(bool refresh, CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken);

        try
        {
            DateTimeOffset now = timeProvider.GetUtcNow();
            bool fresh = _cached is { } c && now - c.FetchedAt < CacheFor && c.Failure is null;
            bool tooSoon = now - _lastAttempt < MinRefresh;

            if (_cached is { } cached && (fresh && !refresh || tooSoon))
            {
                return Active(cached, now) with { FromCache = true };
            }

            _lastAttempt = now;

            try
            {
                ParsedOdds parsed = BetclicParser.Parse(await page.GetHomeAsync(cancellationToken), now);
                _cached = new OddsSnapshot(now, BetclicParser.SourceName, parsed.Events.Select(OddsCatalog.ToMatch).ToList(), parsed.Error, false);
            }
            catch (HttpRequestException ex)
            {
                logger.LogWarning("Betclic odds failed: {Message}", ex.Message);
                _cached = new OddsSnapshot(now, BetclicParser.SourceName, _cached?.Matches ?? [], $"Não consegui obter as odds do Betclic ({ex.Message}).", false);
            }

            return Active(_cached, now);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static OddsSnapshot Active(OddsSnapshot snapshot, DateTimeOffset now) =>
        snapshot with { Matches = snapshot.Matches.Where(m => m.Start > now).ToList() };
}
