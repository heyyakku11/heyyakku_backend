using FluentValidation;
using Yakku.Application.CardShares.DTOs;
using Yakku.Application.CardShares.Interfaces;
using Yakku.Application.Common.Exceptions;
using Yakku.Application.Common.Responses;
using Yakku.Domain.Entities;
using Yakku.Domain.Enums;

namespace Yakku.Application.CardShares.Services
{
    public class CardShareService : ICardShareService
    {
        private readonly ICardShareRepository _repository;
        private readonly IValidator<TrackCardShareRequest> _validator;

        public CardShareService(ICardShareRepository repository, IValidator<TrackCardShareRequest> validator)
        {
            _repository = repository;
            _validator = validator;
        }

        public async Task<CardShareResponse> TrackAsync(
            Guid userId,
            TrackCardShareRequest request,
            CancellationToken cancellationToken = default)
        {
            await _validator.ValidateAndThrowAsync(request, cancellationToken);

            // Only the owner's shares count. A code that does not exist and someone else's card are the same 404,
            // so the endpoint tells nobody which codes are real.
            var shared = await _repository.IncrementAsync(
                userId,
                request.ShareCode!.Trim(),
                (CardShareRoute)request.ShareRoute!.Value,
                cancellationToken)
                ?? throw new AppException(404, ApiErrorCodes.NotFound, "Card not found.", "shareCode");

            return ToResponse(shared);
        }

        private static CardShareResponse ToResponse(CardShare share) => new()
        {
            ShareCode = share.ShareCode,
            CardType = share.CardType.ToString().ToLowerInvariant(),
            Instagram = share.Instagram,
            Whatsapp = share.Whatsapp,
            Snapchat = share.Snapchat,
            Facebook = share.Facebook,
            UpdatedAt = share.UpdatedAt
        };
    }
}
