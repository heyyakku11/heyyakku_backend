using Yakku.Application.Users.Interfaces;

namespace Yakku.Infrastructure.Redis
{
    /// <summary>Stores each user's previewed anonymous name under a single key. Redis errors propagate: without the store a preview cannot be kept.</summary>
    public class RedisPendingAnonymousNames : IPendingAnonymousNames
    {
        private const string Prefix = "anon-name-pending:";

        private readonly IRedisClient _redis;

        public RedisPendingAnonymousNames(IRedisClient redis)
        {
            _redis = redis;
        }

        public Task SetAsync(Guid userId, string name, TimeSpan ttl, CancellationToken cancellationToken = default)
            => _redis.SetAsync(Key(userId), name, ttl, cancellationToken);

        public Task<string?> GetAsync(Guid userId, CancellationToken cancellationToken = default)
            => _redis.GetAsync(Key(userId), cancellationToken);

        public Task ClearAsync(Guid userId, CancellationToken cancellationToken = default)
            => _redis.DeleteAsync(Key(userId), cancellationToken);

        private static string Key(Guid userId) => Prefix + userId.ToString("N");
    }
}
