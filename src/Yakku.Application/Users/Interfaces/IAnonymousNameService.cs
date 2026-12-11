using Yakku.Application.Users.DTOs;

namespace Yakku.Application.Users.Interfaces
{
    public interface IAnonymousNameService
    {
        /// <summary>Generates a free anonymous name and keeps it as the user's pending name (replacing any earlier one). The profile is not changed.</summary>
        Task<AnonymousNameResponse> GenerateAsync(Guid userId, CancellationToken cancellationToken = default);

        /// <summary>Saves the user's pending name to their profile, then discards it from the temporary store.</summary>
        Task<AnonymousNameResponse> SaveAsync(Guid userId, CancellationToken cancellationToken = default);
    }
}
