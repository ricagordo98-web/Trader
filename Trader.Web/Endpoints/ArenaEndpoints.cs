using Trader.Core.Abstractions;
using Trader.Core.Arena;
using Trader.Infrastructure.Arena;

namespace Trader.Web.Endpoints;

public static class ArenaEndpoints
{
    public static IEndpointRouteBuilder MapArenaEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/arena").RequireAuthorization();

        group.MapGet("/", async (IArenaService service, ArenaJobs jobs, CancellationToken cancellationToken) =>
            Results.Ok(new ArenaView(
                await service.GetLiveAsync(cancellationToken),
                await service.GetLastHistoryAsync(cancellationToken),
                jobs.Status)));

        group.MapPost("/live/run", (ArenaJobs jobs) => jobs.TryStartLive(force: true)
            ? Results.Accepted()
            : Results.Problem(title: "A arena já está a correr. Aguarda que termine.", statusCode: StatusCodes.Status409Conflict));

        group.MapPost("/history/run", (ArenaJobs jobs) => jobs.TryStartHistory()
            ? Results.Accepted()
            : Results.Problem(title: "O teste no histórico já está a correr. Aguarda que termine.", statusCode: StatusCodes.Status409Conflict));

        return app;
    }
}
