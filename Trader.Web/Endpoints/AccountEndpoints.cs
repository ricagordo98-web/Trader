using System.Security.Claims;
using Trader.Core.Abstractions;
using Trader.Core.Accounts;

namespace Trader.Web.Endpoints;

public static class AccountEndpoints
{
    public static IEndpointRouteBuilder MapAccountEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/accounts").RequireAuthorization();

        group.MapGet("/", async (bool? archived, ClaimsPrincipal user, IAccountService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.ListAsync(UserId(user), archived ?? false, cancellationToken)));

        group.MapPost("/", async (SaveTradingAccountRequest request, ClaimsPrincipal user, IAccountService service, CancellationToken cancellationToken) =>
            ToResult(await service.CreateAsync(UserId(user), request, cancellationToken)));

        group.MapPut("/{id:long}", async (long id, SaveTradingAccountRequest request, ClaimsPrincipal user, IAccountService service, CancellationToken cancellationToken) =>
            ToResult(await service.UpdateAsync(UserId(user), id, request, cancellationToken)));

        group.MapPost("/{id:long}/archive", async (long id, bool? archived, ClaimsPrincipal user, IAccountService service, CancellationToken cancellationToken) =>
            await service.SetArchivedAsync(UserId(user), id, archived ?? true, cancellationToken) ? Results.NoContent() : Results.NotFound());

        group.MapPost("/suggested", async (ClaimsPrincipal user, IAccountService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.CreateSuggestedAsync(UserId(user), cancellationToken)));

        return app;
    }

    private static string UserId(ClaimsPrincipal user) =>
        user.FindFirstValue(ClaimTypes.NameIdentifier) ?? throw new InvalidOperationException("Authenticated user without an identifier.");

    private static IResult ToResult(JournalResult<TradingAccountDto> result)
    {
        if (result.NotFound)
        {
            return Results.NotFound();
        }

        return result.Value is { } account && result.Errors.Count == 0
            ? Results.Ok(account)
            : Results.Problem(title: string.Join(" ", result.Errors), statusCode: StatusCodes.Status400BadRequest);
    }
}
