using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Trader.Core.Abstractions;
using Trader.Core.LongTerm;
using Trader.Core.Models;
using Trader.Infrastructure.Persistence;

namespace Trader.Infrastructure.LongTerm;

public sealed class CorePlanService(TraderDbContext dbContext) : ICorePlanService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly CorePlan Empty = new(0, []);

    public async Task<CorePlan> GetAsync(string userId, CancellationToken cancellationToken)
    {
        AppSetting? setting = await dbContext.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == Key(userId), cancellationToken);

        return setting is null ? Empty : JsonSerializer.Deserialize<CorePlan>(setting.Value, JsonOptions) ?? Empty;
    }

    public async Task<IReadOnlyList<string>> SaveAsync(string userId, CorePlan plan, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> errors = CorePlanValidator.Validate(plan);

        if (errors.Count > 0)
        {
            return errors;
        }

        CorePlan clean = plan with { Targets = plan.Targets.Select(t => t with { Symbol = t.Symbol.Trim().ToUpperInvariant() }).ToList() };
        string json = JsonSerializer.Serialize(clean, JsonOptions);
        AppSetting? setting = await dbContext.AppSettings.FirstOrDefaultAsync(s => s.Key == Key(userId), cancellationToken);

        if (setting is null)
        {
            dbContext.AppSettings.Add(new AppSetting { Key = Key(userId), Value = json });
        }
        else
        {
            setting.Value = json;
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        return [];
    }

    private static string Key(string userId) => $"core:{userId}";
}
