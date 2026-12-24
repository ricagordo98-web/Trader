using System.Security.Claims;
using Trader.Core.Abstractions;
using Trader.Core.Bets;
using Trader.Infrastructure.Bets;

namespace Trader.Web.Endpoints;

public static class BetsEndpoints
{
    private const int MaxImportBytes = 2 * 1024 * 1024;

    public static IEndpointRouteBuilder MapBetsEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder bets = app.MapGroup("/api/bets").RequireAuthorization();

        bets.MapGet("/", async (ClaimsPrincipal user, IBetsService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.GetOverviewAsync(UserId(user), cancellationToken)));

        bets.MapPost("/", async (SaveBetRequest request, ClaimsPrincipal user, IBetsService service, CancellationToken cancellationToken) =>
            ToResult(await service.PlaceAsync(UserId(user), request, cancellationToken)));

        bets.MapPost("/{id:long}/settle", async (long id, SettleBetRequest request, ClaimsPrincipal user, IBetsService service, CancellationToken cancellationToken) =>
            ToResult(await service.SettleAsync(UserId(user), id, request, cancellationToken)));

        bets.MapDelete("/{id:long}", async (long id, ClaimsPrincipal user, IBetsService service, CancellationToken cancellationToken) =>
            await service.DeleteAsync(UserId(user), id, cancellationToken) switch
            {
                BetDeleteResult.Deleted => Results.NoContent(),
                BetDeleteResult.NotAllowed => Results.Problem(title: "Só podes apagar apostas por resolver (para corrigir um engano). As resolvidas ficam no registo.", statusCode: StatusCodes.Status400BadRequest),
                _ => Results.NotFound()
            });

        bets.MapPut("/limits", async (BetLimits limits, ClaimsPrincipal user, IBetsService service, CancellationToken cancellationToken) =>
        {
            LimitsSaveResult result = await service.SaveLimitsAsync(UserId(user), limits, cancellationToken);

            return result.Errors.Count == 0
                ? Results.Ok(result)
                : Results.Problem(title: string.Join(" ", result.Errors), statusCode: StatusCodes.Status400BadRequest);
        });

        bets.MapPost("/pause", async (PauseRequest request, ClaimsPrincipal user, IBetsService service, CancellationToken cancellationToken) =>
        {
            IReadOnlyList<string> errors = await service.PauseAsync(UserId(user), request.Until, cancellationToken);

            return errors.Count == 0
                ? Results.NoContent()
                : Results.Problem(title: string.Join(" ", errors), statusCode: StatusCodes.Status400BadRequest);
        });

        bets.MapPost("/{id:long}/closing", async (long id, ClosingOddsRequest request, ClaimsPrincipal user, IBetsService service, CancellationToken cancellationToken) =>
            ToResult(await service.SetClosingOddsAsync(UserId(user), id, request, cancellationToken)));

        bets.MapPost("/transfers", async (SaveTransferRequest request, ClaimsPrincipal user, IBetsService service, CancellationToken cancellationToken) =>
        {
            JournalResult<TransferDto> result = await service.AddTransferAsync(UserId(user), request, cancellationToken);

            return result.Value is { } transfer && result.Errors.Count == 0
                ? Results.Ok(transfer)
                : Results.Problem(title: string.Join(" ", result.Errors), statusCode: StatusCodes.Status400BadRequest);
        });

        bets.MapDelete("/transfers/{id:long}", async (long id, ClaimsPrincipal user, IBetsService service, CancellationToken cancellationToken) =>
            await service.DeleteTransferAsync(UserId(user), id, cancellationToken) switch
            {
                BetDeleteResult.Deleted => Results.NoContent(),
                BetDeleteResult.NotAllowed => Results.Problem(title: "Só podes apagar um movimento nas primeiras 24 horas (para corrigir um engano).", statusCode: StatusCodes.Status400BadRequest),
                _ => Results.NotFound()
            });

        RouteGroupBuilder odds = app.MapGroup("/api/odds").RequireAuthorization();

        odds.MapGet("/", async (IOddsService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.GetAsync(false, cancellationToken)));

        odds.MapPost("/refresh", async (IOddsService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.GetAsync(true, cancellationToken)));

        odds.MapPost("/placard", async (bool? force, IOddsService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.RefreshPlacardAsync(force ?? false, cancellationToken)));

        RouteGroupBuilder forecasts = app.MapGroup("/api/forecasts").RequireAuthorization();

        forecasts.MapGet("/", async (ClaimsPrincipal user, IForecastService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.GetAsync(UserId(user), false, false, cancellationToken)));

        forecasts.MapPost("/refresh", async (ClaimsPrincipal user, IForecastService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.GetAsync(UserId(user), true, false, cancellationToken)));

        forecasts.MapPost("/placard", async (ClaimsPrincipal user, IForecastService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.GetAsync(UserId(user), false, true, cancellationToken)));

        forecasts.MapPut("/{id:long}/mine", async (long id, SaveForecastRequest request, ClaimsPrincipal user, IForecastService service, CancellationToken cancellationToken) =>
            ToResult(await service.SaveMineAsync(UserId(user), id, request, cancellationToken)));

        forecasts.MapPut("/{id:long}/result", async (long id, SaveMatchResultRequest request, IForecastService service, CancellationToken cancellationToken) =>
            ToResult(await service.SaveResultAsync(id, request, cancellationToken)));

        RouteGroupBuilder stats = app.MapGroup("/api/match-stats").RequireAuthorization();

        stats.MapGet("/", async (ClaimsPrincipal user, IMatchStatsService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.GetAsync(UserId(user), cancellationToken)));

        stats.MapGet("/{id:long}", async (long id, ClaimsPrincipal user, IMatchStatsService service, CancellationToken cancellationToken) =>
            await service.GetMatchAsync(UserId(user), id, cancellationToken) is { } match ? Results.Ok(match) : Results.NotFound());

        stats.MapPost("/{id:long}/bets", async (long id, SaveStatBetRequest request, ClaimsPrincipal user, IMatchStatsService service, CancellationToken cancellationToken) =>
            ToResult(await service.SaveBetAsync(UserId(user), id, request, cancellationToken)));

        stats.MapDelete("/bets/{id:long}", async (long id, ClaimsPrincipal user, IMatchStatsService service, CancellationToken cancellationToken) =>
            ToResult(await service.DeleteBetAsync(UserId(user), id, cancellationToken)));

        RouteGroupBuilder dreams = app.MapGroup("/api/eurodreams").RequireAuthorization();

        dreams.MapGet("/draws", async (IEuroDreamsService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.ListAsync(cancellationToken)));

        dreams.MapGet("/stats", async (IEuroDreamsService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.GetStatsAsync(cancellationToken)));

        dreams.MapPost("/sync", async (EuroDreamsSyncService sync, CancellationToken cancellationToken) =>
            Results.Ok(await sync.SyncAsync(cancellationToken)));

        RouteGroupBuilder draws = app.MapGroup("/api/euromillions").RequireAuthorization();

        draws.MapGet("/draws", async (IEuroMillionsService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.ListAsync(cancellationToken)));

        draws.MapGet("/stats", async (IEuroMillionsService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.GetStatsAsync(cancellationToken)));

        draws.MapPost("/import", async (HttpRequest request, IEuroMillionsService service, CancellationToken cancellationToken) =>
        {
            if (request.ContentLength > MaxImportBytes)
            {
                return Results.Problem(title: "O texto é demasiado grande (máximo 2 MB).", statusCode: StatusCodes.Status413PayloadTooLarge);
            }

            using StreamReader reader = new(request.Body);
            string text = await reader.ReadToEndAsync(cancellationToken);

            return text.Length > MaxImportBytes
                ? Results.Problem(title: "O texto é demasiado grande (máximo 2 MB).", statusCode: StatusCodes.Status413PayloadTooLarge)
                : Results.Ok(await service.ImportAsync(text, cancellationToken));
        });

        draws.MapPost("/sync", async (EuroMillionsSyncService sync, CancellationToken cancellationToken) =>
            Results.Ok(await sync.SyncAsync(cancellationToken)));

        draws.MapPost("/draws", async (AddDrawRequest request, IEuroMillionsService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.AddAsync(request, cancellationToken)));

        draws.MapDelete("/draws/{date}", async (DateOnly date, IEuroMillionsService service, CancellationToken cancellationToken) =>
            await service.DeleteAsync(date, cancellationToken) ? Results.NoContent() : Results.NotFound());

        return app;
    }

    private static string UserId(ClaimsPrincipal user) =>
        user.FindFirstValue(ClaimTypes.NameIdentifier) ?? throw new InvalidOperationException("Authenticated user without an identifier.");

    private static IResult ToResult(string? error) =>
        error is null ? Results.NoContent() : Results.Problem(title: error, statusCode: StatusCodes.Status400BadRequest);

    private static IResult ToResult(JournalResult<BetDto> result)
    {
        if (result.NotFound)
        {
            return Results.NotFound();
        }

        return result.Value is { } bet && result.Errors.Count == 0
            ? Results.Ok(bet)
            : Results.Problem(title: string.Join(" ", result.Errors), statusCode: StatusCodes.Status400BadRequest);
    }
}
