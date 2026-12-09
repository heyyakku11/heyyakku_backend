using Yakku.Application.Checks.DTOs;

namespace Yakku.Application.Checks.Interfaces
{
    /// <summary>The caller's made fun cards (user_fun_cards): make as a draft, edit until shared, then active.</summary>
    public interface IUserFunCardService
    {
        Task<UserCheckResponse> MakeAsync(Guid userId, MakeCheckRequest request, CancellationToken cancellationToken = default);
        Task<UserChecksPage> GetMineAsync(Guid userId, string? cursor = null, CancellationToken cancellationToken = default);
        Task<UserCheckResponse> GetMineByIdAsync(Guid userFunCardId, Guid userId, CancellationToken cancellationToken = default);
        Task<UserCheckResponse> EditMyAnswerAsync(Guid userFunCardId, Guid userId, CastCheckVoteRequest request, CancellationToken cancellationToken = default);
        Task<UserCheckResponse> GetSharedAsync(string shareCode, Guid? userId, CancellationToken cancellationToken = default);
        Task<UserCheckResponse> CloseMineAsync(Guid userFunCardId, Guid userId, CancellationToken cancellationToken = default);
        Task<UserCheckResponse> ReshareMineAsync(Guid userFunCardId, Guid userId, CancellationToken cancellationToken = default);
        Task DeleteMineAsync(Guid userFunCardId, Guid userId, CancellationToken cancellationToken = default);
        Task<CheckVoteResponse> VoteAsync(string shareCode, Guid userId, CastCheckVoteRequest request, CancellationToken cancellationToken = default);
    }
}
