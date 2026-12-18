using System.Security.Claims;
using Trader.Core.Abstractions;
using Trader.Core.LongTerm;

namespace Trader.Web.Endpoints;

public static class CoreEndpoints
{
    public static IEndpointRouteBuilder MapCoreEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/core").RequireAuthorization();

        group.MapGet("/plan", async (ClaimsPrincipal user, ICorePlanService service, CancellationToken cancellationToken) =>
            Results.Ok(await service.GetAsync(UserId(user), cancellationToken)));

        group.MapPut("/plan", async (CorePlan plan, ClaimsPrincipal user, ICorePlanService service, CancellationToken cancellationToken) =>
        {
            IReadOnlyList<string> errors = await service.SaveAsync(UserId(user), plan, cancellationToken);

            return errors.Count == 0
                ? Results.NoContent()
                : Results.Problem(title: string.Join(" ", errors), statusCode: StatusCodes.Status400BadRequest);
        });

        return app;
    }

    private static string UserId(ClaimsPrincipal user) =>
        user.FindFirstValue(ClaimTypes.NameIdentifier) ?? throw new InvalidOperationException("Authenticated user without an identifier.");
}
