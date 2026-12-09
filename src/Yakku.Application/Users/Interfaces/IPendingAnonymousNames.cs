namespace Yakku.Application.Users.Interfaces
{
    /// <summary>
    /// The one not-yet-saved anonymous name a user is previewing. One entry per user: generating again replaces
    /// the value. It expires on its own when the user neither saves nor regenerates.
    /// </summary>
    public interface IPendingAnonymousNames
    {
        Task SetAsync(Guid userId, string name, TimeSpan ttl, CancellationToken cancellationToken = default);

        Task<string?> GetAsync(Guid userId, CancellationToken cancellationToken = default);

        Task ClearAsync(Guid userId, CancellationToken cancellationToken = default);
    }
}
