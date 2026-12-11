using Yakku.Application.Common;
using Yakku.Application.Common.Exceptions;
using Yakku.Application.Common.Responses;
using Yakku.Application.Users.DTOs;
using Yakku.Application.Users.Interfaces;

namespace Yakku.Application.Users.Services
{
    public class AnonymousNameService : IAnonymousNameService
    {
        private readonly IAnonymousNameAllocator _allocator;
        private readonly IAnonymousNameRepository _repository;
        private readonly IPendingAnonymousNames _pending;

        public AnonymousNameService(
            IAnonymousNameAllocator allocator,
            IAnonymousNameRepository repository,
            IPendingAnonymousNames pending)
        {
            _allocator = allocator;
            _repository = repository;
            _pending = pending;
        }

        public async Task<AnonymousNameResponse> GenerateAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            var ttl = OperationalSettings.AnonymousNames.PendingTtl;
            var previous = await _pending.GetAsync(userId, cancellationToken);

            // Free in the database and in Redis, and held so nobody else is handed or can register it meanwhile.
            var candidate = await _allocator.ReserveAsync(ttl, cancellationToken);
            try
            {
                // Same per-user key: the value is replaced, no second key is created.
                await _pending.SetAsync(userId, candidate, ttl, cancellationToken);
            }
            catch
            {
                await _allocator.ReleaseAsync(candidate, CancellationToken.None);
                throw;
            }

            if (!string.IsNullOrEmpty(previous) && !string.Equals(previous, candidate, StringComparison.OrdinalIgnoreCase))
            {
                await _allocator.ReleaseAsync(previous, CancellationToken.None);
            }

            return new AnonymousNameResponse { AnonymousName = candidate, ExpiresAt = DateTime.UtcNow.Add(ttl) };
        }

        public async Task<AnonymousNameResponse> SaveAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            var name = await _pending.GetAsync(userId, cancellationToken);
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new AppException(404, ApiErrorCodes.NotFound, "No pending anonymous name. Generate one first.");
            }

            // Database first: the temporary entry is only removed once the name is really saved.
            var result = await _repository.TryUpdateAsync(userId, name, cancellationToken);

            switch (result)
            {
                case AnonymousNameUpdateResult.Updated:
                    await DiscardAsync(userId, name);
                    return new AnonymousNameResponse { AnonymousName = name };

                case AnonymousNameUpdateResult.ProfileNotFound:
                    throw new AppException(404, ApiErrorCodes.NotFound, "User profile not found.");

                default:
                    await DiscardAsync(userId, name);
                    throw new AppException(
                        409,
                        ApiErrorCodes.AnonymousNameUnavailable,
                        "That name was just taken. Generate a new one.",
                        "anonymousName");
            }
        }

        // Best effort: both entries expire on their own if Redis is briefly unreachable.
        private async Task DiscardAsync(Guid userId, string name)
        {
            try
            {
                await _pending.ClearAsync(userId, CancellationToken.None);
                await _allocator.ReleaseAsync(name, CancellationToken.None);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
            }
        }
    }
}
