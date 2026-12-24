using System.Net;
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

public sealed class OddsService(IBetclicPage page, IPlacardPage placard, TimeProvider timeProvider, ILogger<OddsService> logger) : IOddsService
{
    public static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan MinRefresh = TimeSpan.FromMinutes(2);

    public static readonly TimeSpan RetryAfterRefusal = TimeSpan.FromHours(6);

    public static readonly TimeSpan PlacardCacheFor = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan PlacardMinRefresh = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan PlacardRetryAfterFailure = TimeSpan.FromMinutes(1);

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly SemaphoreSlim PlacardGate = new(1, 1);
    private static OddsSnapshot? _cached;
    private static DateTimeOffset _lastAttempt = DateTimeOffset.MinValue;
    private static bool _refused;
    private static IReadOnlyList<OddsEvent> _placardEvents = [];
    private static DateTimeOffset? _placardAt;
    private static string? _placardFailure;
    private static DateTimeOffset _placardAttempt = DateTimeOffset.MinValue;

    public static void ResetCache()
    {
        _cached = null;
        _refused = false;
        _lastAttempt = DateTimeOffset.MinValue;
        _placardEvents = [];
        _placardAt = null;
        _placardFailure = null;
        _placardAttempt = DateTimeOffset.MinValue;
    }

    public async Task<OddsSnapshot> GetAsync(bool refresh, CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken);

        try
        {
            DateTimeOffset now = timeProvider.GetUtcNow();
            bool fresh = _cached is { } c && now - c.FetchedAt < CacheFor && c.Failure is null;
            bool tooSoon = now - _lastAttempt < (_refused ? RetryAfterRefusal : MinRefresh);

            if (_cached is { } cached && (fresh && !refresh || tooSoon))
            {
                return WithPlacard(Active(cached, now) with { FromCache = true }, now);
            }

            _lastAttempt = now;
            _refused = false;

            try
            {
                ParsedOdds parsed = BetclicParser.Parse(await page.GetHomeAsync(cancellationToken), now);
                _cached = new OddsSnapshot(now, BetclicParser.SourceName, parsed.Events.Select(OddsCatalog.ToMatch).ToList(), parsed.Error, false);
            }
            catch (HttpRequestException ex)
            {
                logger.LogWarning("Betclic odds failed: {Message}", ex.Message);
                _refused = ex.StatusCode == HttpStatusCode.Forbidden;
                _cached = new OddsSnapshot(now, BetclicParser.SourceName, _cached?.Matches ?? [], $"Não consegui obter as odds do Betclic ({ex.Message}).", false);
            }

            return WithPlacard(Active(_cached, now), now);
        }
        finally
        {
            Gate.Release();
        }
    }

    public async Task<OddsSnapshot> RefreshPlacardAsync(bool force, CancellationToken cancellationToken)
    {
        await PlacardGate.WaitAsync(cancellationToken);

        try
        {
            DateTimeOffset now = timeProvider.GetUtcNow();
            bool fresh = _placardAt is { } at && now - at < PlacardCacheFor && _placardFailure is null;

            if ((!fresh || force) && now - _placardAttempt >= (_placardFailure is null ? PlacardMinRefresh : PlacardRetryAfterFailure))
            {
                _placardAttempt = now;
                await ReadPlacardAsync(now, cancellationToken);
            }
        }
        finally
        {
            PlacardGate.Release();
        }

        return await GetAsync(false, cancellationToken);
    }

    private async Task ReadPlacardAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            IReadOnlyList<string> pages = await placard.GetRenderedPagesAsync(cancellationToken);
            TimeZoneInfo zone = PlacardParser.LisbonZone();
            List<ParsedOdds> parsed = pages.Select(p => PlacardParser.Parse(p, now, zone)).ToList();
            List<OddsEvent> events = parsed.SelectMany(p => p.Events).DistinctBy(e => e.EventId).OrderBy(e => e.Start).ToList();

            if (events.Count == 0)
            {
                _placardFailure = parsed.Select(p => p.Error).FirstOrDefault(e => e is not null);
                return;
            }

            _placardEvents = events;
            _placardAt = now;
            _placardFailure = null;
        }
        catch (PlacardUnavailableException ex)
        {
            logger.LogWarning("Placard odds failed: {Message}", ex.Message);
            _placardFailure = ex.Message;
        }
        catch (OperationCanceledException)
        {
            _placardAttempt = DateTimeOffset.MinValue;
            throw;
        }
    }

    private static OddsSnapshot WithPlacard(OddsSnapshot snapshot, DateTimeOffset now)
    {
        if (_placardAt is null && _placardFailure is null)
        {
            return snapshot;
        }

        OddsAttachment attachment = OddsMatcher.Attach(snapshot.Matches, _placardEvents.Where(e => e.Start > now).ToList());

        return snapshot with { Matches = attachment.Matches, PlacardOnly = attachment.Unpaired, PlacardNote = _placardFailure, PlacardAt = _placardAt };
    }

    private static OddsSnapshot Active(OddsSnapshot snapshot, DateTimeOffset now) =>
        snapshot with { Matches = snapshot.Matches.Where(m => m.Start > now).ToList() };
}
