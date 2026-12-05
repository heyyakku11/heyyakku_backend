using Microsoft.EntityFrameworkCore;

namespace Yakku.Infrastructure.Persistence;

/// <summary>
/// Spends a user's one free ask back. A single conditional update (<c>free_ask_consumed_at IS NULL</c>) decides who
/// spends it, so two requests at once cannot both win, and the first time stays on record. Only the ask path calls
/// it, when it starts a free-ask conversation. Buying a plan or a card unlock never spends the free ask.
/// </summary>
internal static class FreeAskConsumption
{
    /// <summary>True when this call spent it; false when it was already spent (or the user does not exist).</summary>
    public static async Task<bool> TryConsumeAsync(
        YakkuDbContext context,
        Guid userId,
        DateTime utcNow,
        CancellationToken cancellationToken)
    {
        var changed = await context.Users
            .Where(user => user.Id == userId && user.FreeAskConsumedAt == null)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(user => user.FreeAskConsumedAt, utcNow)
                    .SetProperty(user => user.UpdatedAt, utcNow),
                cancellationToken);
        return changed > 0;
    }
}
