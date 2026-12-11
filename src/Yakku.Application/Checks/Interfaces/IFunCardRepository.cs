using Yakku.Domain.Entities;

namespace Yakku.Application.Checks.Interfaces
{
    /// <summary>The admin-made fun card catalog (tables fun_cards and fun_card_options).</summary>
    public interface IFunCardRepository
    {
        /// <summary>Fun cards (with options and theme), oldest first. Only active ones when <paramref name="activeOnly"/>.</summary>
        Task<List<FunCard>> GetAllAsync(bool activeOnly, CancellationToken cancellationToken = default);

        /// <summary>An active fun card with its options and theme, untracked; null when missing or inactive.</summary>
        Task<FunCard?> GetActiveByIdAsync(Guid id, CancellationToken cancellationToken = default);

        /// <summary>A tracked fun card with its options, for editing or deleting.</summary>
        Task<FunCard?> GetForUpdateAsync(Guid id, CancellationToken cancellationToken = default);

        Task AddAsync(FunCard funCard, CancellationToken cancellationToken = default);

        /// <summary>Deletes the card even when users already made it: their made copies (answers, votes, share links) go first, in one transaction.</summary>
        Task DeleteWithUsageAsync(FunCard funCard, CancellationToken cancellationToken = default);

        Task SaveAsync(CancellationToken cancellationToken = default);
    }
}
